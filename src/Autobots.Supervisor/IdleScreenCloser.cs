namespace Autobots.Supervisor;

/// <summary>Closes the screens that nothing used for a while. Once a minute is often enough.</summary>
public sealed class IdleScreenCloser(ScreenService screens, ILogger<IdleScreenCloser> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await screens.CloseIdleScreensAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            logger.LogWarning(exception, "The idle screen closer stopped.");
        }
    }
}
