using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Autobots.Agent;

/// <summary>Starts a run at once in this process. Call it after the transaction that made the run due.</summary>
public interface IRunWaker
{
    /// <summary>Starts the run as an independent task. It never throws and never waits for the run.</summary>
    void Wake(Guid runId);
}

/// <summary>
/// Holds the runs of this process. A run starts as its own task, with no queue or slot in front of it.
/// When the process stops, the host asks each run to hand over, so another process takes it at once.
/// </summary>
// The handover source lives as long as the process, so it needs no dispose.
#pragma warning disable CA1001
public sealed partial class RunHost(RunExecutor executor, ILogger<RunHost> logger) : IRunWaker, IHostedService
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, Task> _running = [];
    private readonly CancellationTokenSource _handover = new();

    public void Wake(Guid runId)
    {
        lock (_gate)
        {
            if (_handover.IsCancellationRequested || _running.ContainsKey(runId))
            {
                return;
            }

            _running[runId] = RunAsync(runId);
        }
    }

    /// <summary>Completes when no run is active in this process. Tests use it to wait for a reply.</summary>
    public async Task WhenIdleAsync()
    {
        while (true)
        {
            Task[] tasks;
            lock (_gate)
            {
                tasks = [.. _running.Values];
            }

            if (tasks.Length == 0)
            {
                return;
            }

            await Task.WhenAll(tasks);
        }
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Hands every run of this process to another process. The wait ends when the host gives up its stop time.</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _handover.CancelAsync();
        try
        {
            await WhenIdleAsync().WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // The host ran out of time. The leases run out and a worker takes the runs.
        }
    }

    private async Task RunAsync(Guid runId)
    {
        await Task.Yield();
        try
        {
            await executor.ExecuteAsync(runId, _handover.Token);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            LogFailed(logger, runId, e);
        }
        finally
        {
            lock (_gate)
            {
                _running.Remove(runId);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Run {RunId} ended with an error. The backup job starts it again.")]
    private static partial void LogFailed(ILogger logger, Guid runId, Exception e);
}
