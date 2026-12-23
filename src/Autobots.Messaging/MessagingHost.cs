using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Autobots.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Autobots.Messaging;

public sealed class MessagingOptions
{
    /// <summary>The slow safety net: how often the host renews its leases and looks for new or lost connections.</summary>
    public TimeSpan SyncInterval { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>60 seconds, so a lease stays held through one slow open (30 seconds) and the next sync interval (10 seconds) after the last renewal.</summary>
    public TimeSpan LeaseTtl { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>The most the host waits after a failed open, before it tries again. Each failure in a row doubles the wait, from <see cref="SyncInterval"/>.</summary>
    public TimeSpan MaxBackoff { get; set; } = TimeSpan.FromMinutes(5);
}

/// <summary>
/// Holds the open connections of this process. One process holds one connection of a bot, because the connection takes the lease
/// <c>messaging:{id}</c> first. A change of a connection or a new bot message wakes the host at once. The interval is only a safety net.
/// </summary>
public sealed partial class MessagingHost(
    IServiceScopeFactory scopes,
    MessagingProviders providers,
    MessagingRelay relay,
    SecretProtector protector,
    MessagingOptions options,
    ILogger<MessagingHost> logger) : BackgroundService
{
    public static string LeaseKey(Guid connectionId) => $"messaging:{connectionId:D}";

    private readonly Dictionary<Guid, Open> _open = [];
    private readonly Dictionary<Guid, OpenRetry> _retries = [];
    private readonly SemaphoreSlim _wake = new(0, 1);
    private int _syncWanted = 1;

    /// <summary>Tells the host that a connection changed. The next pass opens, closes or replaces connections.</summary>
    public void WakeSync()
    {
        Volatile.Write(ref _syncWanted, 1);
        WakeDeliver();
    }

    /// <summary>Tells the host that a thread has news. The next pass sends the finished bot messages.</summary>
    public void WakeDeliver()
    {
        try
        {
            _wake.Release();
        }
        catch (SemaphoreFullException)
        {
            // A pass is already due.
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    if (!await _wake.WaitAsync(options.SyncInterval, stoppingToken))
                    {
                        Volatile.Write(ref _syncWanted, 1);
                    }

                    await PassAsync(stoppingToken);
                }
                catch (Exception e) when (e is NpgsqlException or InvalidOperationException or DbUpdateException or HttpRequestException)
                {
                    LogPassFailed(logger, e);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await CloseAllAsync();
    }

    /// <summary>Runs one pass: sync the connections when due, then deliver. Tests call it directly.</summary>
    public async Task PassAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _syncWanted, 0) == 1)
        {
            await SyncAsync(cancellationToken);
        }

        foreach (var (id, open) in _open.ToList())
        {
            try
            {
                await relay.DeliverAsync(id, open.Session, cancellationToken);
            }
            catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException)
            {
                // The position of the conversation did not move, so the next pass sends the message again.
                LogDeliverFailed(logger, id, e);
            }
        }
    }

    /// <summary>
    /// Closes connections that are gone, lost or hold a replaced credential, renews the leases that are held,
    /// and opens the connections that no process holds, at the same time. A close in this pass lets the opens start again at once.
    /// </summary>
    private async Task SyncAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var wanted = await (from c in db.MessagingConnections
                            join b in db.Bots on c.BotId equals b.Id
                            where b.ArchivedAt == null
                            select new { c.Id, c.EncryptedCredential }).ToListAsync(cancellationToken);
        var wantedById = wanted.ToDictionary(c => c.Id);
        foreach (var id in _retries.Keys.Where(id => !wantedById.ContainsKey(id)).ToList())
        {
            _retries.Remove(id);
        }

        var leases = new LeaseStore(db);
        foreach (var (id, open) in _open.ToList())
        {
            if (!wantedById.TryGetValue(id, out var stored))
            {
                await CloseAsync(id, release: true);
            }
            else if (stored.EncryptedCredential != open.EncryptedCredential || open.Session.IsLost)
            {
                await CloseAsync(id, release: true);
            }
            else if (!await leases.RenewAsync(LeaseKey(id), open.Fence, options.LeaseTtl, cancellationToken))
            {
                await CloseAsync(id, release: false);
            }
        }

        var toOpen = wantedById
            .Where(pair => !_open.ContainsKey(pair.Key)
                && !(_retries.TryGetValue(pair.Key, out var retry)
                    && retry.EncryptedCredential == pair.Value.EncryptedCredential
                    && retry.NextAttempt > DateTimeOffset.UtcNow))
            .Select(pair => TryOpenAsync(pair.Key, _retries.GetValueOrDefault(pair.Key), cancellationToken))
            .ToArray();
        foreach (var attempt in await Task.WhenAll(toOpen))
        {
            if (attempt.Opened is { } opened)
            {
                _open[attempt.Id] = opened;
            }

            if (attempt.RemoveRetry)
            {
                _retries.Remove(attempt.Id);
            }
            else if (attempt.Retry is { } retry)
            {
                _retries[attempt.Id] = retry;
            }
        }
    }

    private async Task<OpenAttempt> TryOpenAsync(Guid id, OpenRetry? priorRetry, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var leases = new LeaseStore(db);
        long? fence = null;
        MessagingConnection? connection = null;
        try
        {
            if (await leases.TakeAsync(LeaseKey(id), options.LeaseTtl, cancellationToken) is not { } taken)
            {
                return new OpenAttempt(id, null, null, false);
            }

            fence = taken;
            connection = await db.MessagingConnections.AsNoTracking().FirstAsync(c => c.Id == id, cancellationToken);
            var credential = protector.Unprotect(connection.EncryptedCredential);
            var session = await providers.Get(connection.Provider)
                .OpenAsync(credential, message => relay.ReceiveAsync(id, message, CancellationToken.None), cancellationToken);
            return new OpenAttempt(id, new Open(session, fence.Value, connection.EncryptedCredential), null, true);
        }
        catch (OperationCanceledException)
        {
            if (fence is { } held)
            {
                await ReleaseLeaseAsync(leases, id, held);
            }

            return new OpenAttempt(id, null, null, false);
        }
        catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException)
        {
            // The next pass tries again after a wait, unless the credential changed. The lease is released so another process can try too.
            LogOpenFailed(logger, id, e);
            if (fence is { } held)
            {
                await ReleaseLeaseAsync(leases, id, held);
            }

            if (connection is not null)
            {
                var failures = priorRetry is not null && priorRetry.EncryptedCredential == connection.EncryptedCredential
                    ? priorRetry.Failures + 1
                    : 1;
                return new OpenAttempt(id, null, new OpenRetry(connection.EncryptedCredential, failures, DateTimeOffset.UtcNow + BackoffDelay(failures)), false);
            }

            return new OpenAttempt(id, null, null, false);
        }
    }

    private async Task ReleaseLeaseAsync(LeaseStore leases, Guid id, long fence)
    {
        try
        {
            await leases.ReleaseAsync(LeaseKey(id), fence, CancellationToken.None);
        }
        catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException)
        {
            // The lease expires by itself.
            LogReleaseFailed(logger, id, e);
        }
    }

    private TimeSpan BackoffDelay(int failures)
    {
        var delay = options.SyncInterval > options.MaxBackoff ? options.MaxBackoff : options.SyncInterval;
        for (var i = 1; i < failures && delay < options.MaxBackoff; i++)
        {
            delay = TimeSpan.FromTicks(Math.Min(options.MaxBackoff.Ticks, delay.Ticks * 2));
        }

        return delay;
    }

    private async Task CloseAsync(Guid id, bool release)
    {
        _retries.Remove(id);
        if (!_open.Remove(id, out var open))
        {
            return;
        }

        await open.Session.DisposeAsync();
        if (release)
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
            await new LeaseStore(db).ReleaseAsync(LeaseKey(id), open.Fence, CancellationToken.None);
        }
    }

    /// <summary>Closes every connection and releases its lease, so another process takes it at once.</summary>
    public async Task CloseAllAsync()
    {
        foreach (var id in _open.Keys.ToList())
        {
            try
            {
                await CloseAsync(id, release: true);
            }
            catch (Exception e) when (e is NpgsqlException or InvalidOperationException)
            {
                // The lease expires by itself.
                LogDeliverFailed(logger, id, e);
            }
        }
    }

    private sealed record Open(IMessagingSession Session, long Fence, string EncryptedCredential);

    private sealed record OpenRetry(string EncryptedCredential, int Failures, DateTimeOffset NextAttempt);

    private sealed record OpenAttempt(Guid Id, Open? Opened, OpenRetry? Retry, bool RemoveRetry);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The messaging pass failed. It will run again.")]
    private static partial void LogPassFailed(ILogger logger, Exception e);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The messaging connection {ConnectionId} did not open.")]
    private static partial void LogOpenFailed(ILogger logger, Guid connectionId, Exception e);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The lease of messaging connection {ConnectionId} was not released. It ends when its time runs out.")]
    private static partial void LogReleaseFailed(ILogger logger, Guid connectionId, Exception e);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The messaging connection {ConnectionId} could not deliver. It will try again.")]
    private static partial void LogDeliverFailed(ILogger logger, Guid connectionId, Exception e);
}

/// <summary>Wakes the host at once. It listens for a changed connection and for thread signals, and the host does the work.</summary>
public sealed partial class MessagingListener(NpgsqlDataSource dataSource, MessagingHost host, ILogger<MessagingListener> logger) : BackgroundService
{
    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(1);
    private const string ThreadPrefix = "thread:";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var connection = await dataSource.OpenConnectionAsync(stoppingToken);
                connection.Notification += (_, e) =>
                {
                    if (e.Channel == MessagingService.Channel)
                    {
                        host.WakeSync();
                    }
                    else if (e.Payload.StartsWith(ThreadPrefix, StringComparison.Ordinal))
                    {
                        host.WakeDeliver();
                    }
                };
                foreach (var channel in new[] { MessagingService.Channel, PostgresSignalPublisher.Channel })
                {
                    await using var listen = new NpgsqlCommand($"LISTEN {channel}", connection);
                    await listen.ExecuteNonQueryAsync(stoppingToken);
                }

                // A change during a lost connection is not lost: the interval of the host finds it.
                host.WakeSync();
                while (true)
                {
                    await connection.WaitAsync(stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e) when (e is NpgsqlException or IOException or InvalidOperationException)
            {
                LogLost(logger, e);
                await Task.Delay(ReconnectDelay, stoppingToken);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The messaging listener lost its Postgres connection. It will connect again.")]
    private static partial void LogLost(ILogger logger, Exception e);
}
