using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Autobots.Agent;

/// <summary>
/// A slow safety net for runs that no process holds. It wakes a run when its backup job is due
/// (a lost start, or a failed attempt) and when the run says it is running but its lease ran out (a dead holder).
/// A woken run takes its lease first, so a run that is alive is never started twice.
/// </summary>
public sealed partial class RunSweeper(IServiceScopeFactory scopes, RunHost host, RunOptions options, ILogger<RunSweeper> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.SweepInterval);
        try
        {
            do
            {
                try
                {
                    await SweepOnceAsync(stoppingToken);
                }
                catch (Exception e) when (e is NpgsqlException or InvalidOperationException or DbUpdateException)
                {
                    LogFailed(logger, e);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Wakes every run that needs a holder. Returns the run ids.</summary>
    public async Task<IReadOnlyList<Guid>> SweepOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var due = await db.Database
            .SqlQuery<Guid>($"""
                SELECT run_id AS "Value" FROM run_jobs WHERE run_at <= clock_timestamp()
                UNION
                SELECT r.id AS "Value" FROM runs r
                WHERE r.status = 'running'
                  AND NOT EXISTS (SELECT 1 FROM leases l WHERE l.key = 'run:' || r.id::text AND l.expires_at > clock_timestamp())
                """)
            .ToListAsync(cancellationToken);
        foreach (var id in due)
        {
            host.Wake(id);
        }

        return due;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The run sweep failed. It will run again.")]
    private static partial void LogFailed(ILogger logger, Exception e);
}

/// <summary>Starts a run at once when another process hands it over. It listens for the notification of the executor.</summary>
public sealed partial class RunWakeListener(NpgsqlDataSource dataSource, RunHost host, ILogger<RunWakeListener> logger) : BackgroundService
{
    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var connection = await dataSource.OpenConnectionAsync(stoppingToken);
                connection.Notification += (_, e) =>
                {
                    if (Guid.TryParse(e.Payload, out var runId))
                    {
                        host.Wake(runId);
                    }
                };
                await using (var listen = new NpgsqlCommand($"LISTEN {RunExecutor.Channel}", connection))
                {
                    await listen.ExecuteNonQueryAsync(stoppingToken);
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
                // A missed notification is not lost: the sweep finds the due backup job.
                LogLost(logger, e);
                await Task.Delay(ReconnectDelay, stoppingToken);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The run listener lost its Postgres connection. It will connect again.")]
    private static partial void LogLost(ILogger logger, Exception e);
}
