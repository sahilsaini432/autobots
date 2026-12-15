using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Autobots.Agent.Computers;

/// <summary>
/// Ends the screen control leases that expired: it stops the control in the supervisor and removes
/// the row, so the screen leaves the controlled state and the idle close can take it. This is a
/// slow safety net for a page that stopped renewing; only a worker runs it.
/// </summary>
public sealed partial class ScreenLeaseExpirer(
    IServiceScopeFactory scopes,
    SandboxHost host,
    ILogger<ScreenLeaseExpirer> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (host.Provider is not IScreenProvider)
        {
            return;
        }

        using var timer = new PeriodicTimer(Interval);
        while (await WaitAsync(timer, stoppingToken))
        {
            try
            {
                await ExpireAsync(stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                LogExpireFailed(logger, e);
            }
        }
    }

    /// <summary>Ends each expired lease once. Returns how many it ended.</summary>
    public async Task<int> ExpireAsync(CancellationToken cancellationToken)
    {
        var provider = host.Provider;
        if (provider is not IScreenProvider screens)
        {
            return 0;
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var now = DateTimeOffset.UtcNow;
        var expired = await db.ScreenControlLeases
            .Where(l => l.ExpiresAt <= now)
            .Join(db.Computers, l => l.ComputerId, c => c.Id, (l, c) => new { l.Id, c.ExternalId })
            .ToListAsync(cancellationToken);
        var ended = 0;
        foreach (var lease in expired)
        {
            // The delete takes the lease only while it is still expired, so two workers do not end it twice.
            var claimed = await db.ScreenControlLeases
                .Where(l => l.Id == lease.Id && l.ExpiresAt <= now)
                .ExecuteDeleteAsync(cancellationToken);
            if (claimed != 1)
            {
                continue;
            }

            if (lease.ExternalId is { Length: > 0 } handle)
            {
                await ReleaseControlAsync(screens, handle, lease.Id.ToString("N"), cancellationToken);
            }

            ended++;
        }

        return ended;
    }

    /// <summary>
    /// Stops the control of the token on every screen of the computer. Only the screen whose
    /// control token matches stops; the other calls change nothing.
    /// </summary>
    private static async Task ReleaseControlAsync(IScreenProvider screens, string handle, string controlToken, CancellationToken cancellationToken)
    {
        try
        {
            var computerScreens = await screens.ListScreensAsync(handle, cancellationToken);
            foreach (var screen in computerScreens)
            {
                await screens.SetScreenModeAsync(handle, screen.ScreenId, false, controlToken, cancellationToken);
            }
        }
        catch (HttpRequestException)
        {
            // The computer or the screen is already gone; the row is the authority.
        }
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "The screen lease expirer failed.")]
    private static partial void LogExpireFailed(ILogger logger, Exception e);
}
