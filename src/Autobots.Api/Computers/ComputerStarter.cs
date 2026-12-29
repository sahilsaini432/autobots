using Autobots.Agent.Computers;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Api.Computers;

/// <summary>
/// Starts the computer of a new bot after the request that made the bot. The first start can download the image, so the
/// request does not wait. When the start fails, the first use of the computer starts it again.
/// </summary>
internal sealed partial class ComputerStarter(
    IServiceScopeFactory scopes,
    SandboxHost host,
    ComputerOptions options,
    IHostApplicationLifetime lifetime,
    ILogger<ComputerStarter> logger)
{
    public void Start(Guid botId)
    {
        if (options.StartOnCreate && host.Provider is not null)
        {
            _ = Task.Run(() => StartAsync(botId), CancellationToken.None);
        }
    }

    private async Task StartAsync(Guid botId)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var computers = scope.ServiceProvider.GetRequiredService<ComputerService>();
            var open = await computers.OpenAsync(botId, lifetime.ApplicationStopping);

            // The bot can be deleted while its computer starts. Its container must not stay.
            var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
            if (!await db.Computers.AnyAsync(c => c.Id == open.ComputerId, lifetime.ApplicationStopping))
            {
                await open.Provider.DeleteAsync(open.Handle, lifetime.ApplicationStopping);
            }
        }
        catch (Exception e)
        {
            LogStartFailed(e, botId);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The computer of the new bot {BotId} did not start.")]
    private partial void LogStartFailed(Exception exception, Guid botId);
}
