using Autobots.Agent.Integrations;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Autobots.Agent.Tools;

/// <summary>Gives the tools of the OpenAPI and GraphQL integrations that are attached to a bot.</summary>
public sealed partial class ApiToolSource(IServiceScopeFactory scopes, ApiSources sources, Microsoft.Extensions.Logging.ILogger<ApiToolSource> logger) : IBotToolSource
{
    public async Task<IReadOnlyList<ITool>> ToolsAsync(Guid botId, bool forRun, CancellationToken cancellationToken)
    {
        List<(Guid Id, string Name)> attached;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
            attached = (await db.BotIntegrations
                .Where(b => b.BotId == botId)
                .Join(db.Integrations, b => b.IntegrationId, i => i.Id, (_, i) => new { i.Id, i.Name, i.Transport })
                .Where(i => i.Transport == IntegrationCatalog.OpenApi || i.Transport == IntegrationCatalog.GraphQl)
                .OrderBy(i => i.Name).ThenBy(i => i.Id)
                .ToListAsync(cancellationToken)).Select(i => (i.Id, i.Name)).ToList();
        }

        var tools = new List<ITool>();
        var used = new HashSet<string>();
        foreach (var (id, name) in attached)
        {
            try
            {
                tools.AddRange((await sources.ToolsAsync(id, name, cancellationToken)).Where(t => used.Add(t.Definition.Name)));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // A source that is down must not stop the run. The bot works with the tools that it has.
                LogUnavailable(logger, id, e);
            }
        }

        return tools;
    }

    [Microsoft.Extensions.Logging.LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "The integration {IntegrationId} is not available for a run.")]
    private static partial void LogUnavailable(Microsoft.Extensions.Logging.ILogger logger, Guid integrationId, Exception e);
}
