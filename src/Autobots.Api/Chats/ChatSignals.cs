using Autobots.Data.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Autobots.Api.Chats;

/// <summary>
/// Listens for Postgres notifications and sends each one to the SignalR group with the same name.
/// After a lost connection it tells all clients to read again, because a notification could be missed.
/// </summary>
public sealed partial class SignalListener(NpgsqlDataSource dataSource, IHubContext<ChatHub> hub, ILogger<SignalListener> logger) : BackgroundService
{
    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(1);

    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes when the first <c>LISTEN</c> is active. Tests wait for it.</summary>
    public Task Ready => _ready.Task;

    private readonly Lock _waitersLock = new();
    private readonly Dictionary<string, List<TaskCompletionSource>> _waiters = [];

    /// <summary>
    /// Starts to wait for the next signal of a topic in this process. Call it before the caller reads the state, so a
    /// signal between the read and the wait is not lost. The task also completes after a lost connection, because a
    /// signal could be missed then.
    /// </summary>
    public Task NextAsync(string topic, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_waitersLock)
        {
            if (!_waiters.TryGetValue(topic, out var list))
            {
                _waiters[topic] = list = [];
            }

            list.Add(waiter);
        }

        return WaitAsync(topic, waiter, timeout, cancellationToken);
    }

    private async Task WaitAsync(string topic, TaskCompletionSource waiter, TimeSpan timeout, CancellationToken cancellationToken)
    {
        try
        {
            await waiter.Task.WaitAsync(timeout, cancellationToken);
        }
        catch (TimeoutException)
        {
            // The caller reads the state again.
        }
        finally
        {
            lock (_waitersLock)
            {
                if (_waiters.TryGetValue(topic, out var list) && list.Remove(waiter) && list.Count == 0)
                {
                    _waiters.Remove(topic);
                }
            }
        }
    }

    private void Wake(string? topic)
    {
        List<TaskCompletionSource> woken;
        lock (_waitersLock)
        {
            woken = topic is null
                ? _waiters.Values.SelectMany(l => l).ToList()
                : _waiters.TryGetValue(topic, out var list) ? [.. list] : [];
        }

        foreach (var waiter in woken)
        {
            waiter.TrySetResult();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var recovering = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var connection = await dataSource.OpenConnectionAsync(stoppingToken);
                connection.Notification += (_, e) => _ = ForwardAsync(e.Payload);
                await using (var listen = new NpgsqlCommand($"LISTEN {PostgresSignalPublisher.Channel}", connection))
                {
                    await listen.ExecuteNonQueryAsync(stoppingToken);
                }

                _ready.TrySetResult();
                if (recovering)
                {
                    Wake(null);
                    await hub.Clients.All.SendAsync("resync", stoppingToken);
                    recovering = false;
                }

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
                recovering = true;
                await Task.Delay(ReconnectDelay, stoppingToken);
            }
        }
    }

    private async Task ForwardAsync(string topic)
    {
        Wake(topic);
        try
        {
            await hub.Clients.Group(topic).SendAsync("changed", topic);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            LogForwardFailed(logger, e);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The signal listener lost its Postgres connection. It will connect again.")]
    private static partial void LogLost(ILogger logger, Exception e);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A signal could not be sent to the clients.")]
    private static partial void LogForwardFailed(ILogger logger, Exception e);
}
