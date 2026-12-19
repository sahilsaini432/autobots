using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Autobots.Agent.Computers;

/// <summary>
/// Stops the computers that no tool used for <see cref="ComputerOptions.IdleTimeout"/>. The workspace stays,
/// and the next tool call starts the computer again. This is a slow safety net: only a worker runs it.
/// </summary>
public sealed partial class ComputerIdleStopper(
    IServiceScopeFactory scopes,
    SandboxHost host,
    ComputerOptions options,
    ILogger<ComputerIdleStopper> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (host.Provider is null)
        {
            return;
        }

        using var timer = new PeriodicTimer(options.CheckInterval);
        while (await WaitAsync(timer, stoppingToken))
        {
            try
            {
                await StopIdleAsync(stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                LogStopFailed(logger, e);
            }
        }
    }

    /// <summary>Stops each idle computer once. Returns how many it stopped.</summary>
    public async Task<int> StopIdleAsync(CancellationToken cancellationToken)
    {
        var kinds = host.Providers.Select(p => p.Id).ToList();
        if (kinds.Count == 0)
        {
            return 0;
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var cutoff = DateTimeOffset.UtcNow - options.IdleTimeout;
        var idle = await db.Computers
            .Where(c => kinds.Contains(c.Kind) && c.State == "running" && c.ExternalId != null && c.LastUsedAt < cutoff)
            .Select(c => new { c.Id, c.ExternalId, c.Kind })
            .ToListAsync(cancellationToken);
        var stopped = 0;
        foreach (var computer in idle)
        {
            // The update takes the computer only if nobody used it since the list was read.
            var claimed = await db.Computers.Where(c => c.Id == computer.Id && c.State == "running" && c.LastUsedAt < cutoff)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.State, "stopped"), cancellationToken);
            if (claimed == 1)
            {
                await host.Find(computer.Kind)!.StopAsync(computer.ExternalId!, cancellationToken);
                stopped++;
            }
        }

        return stopped;
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken cancellationToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The idle stop of computers failed.")]
    private static partial void LogStopFailed(ILogger logger, Exception e);
}
