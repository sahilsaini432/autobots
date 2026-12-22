using Autobots.Agent.Computers;
using Autobots.Agent.Integrations;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Autobots.Agent.Tools;

/// <summary>One tool of an MCP server that runs in the computer of a bot.</summary>
public sealed class ComputerMcpTool(SandboxHost host, Guid integrationId, string serverToolName, ToolDefinition definition) : ComputerTool(host)
{
    public override ToolDefinition Definition => definition;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1822", Justification = "The timeout is a property of the tool interface.")]
    public TimeSpan? Timeout => TimeSpan.FromSeconds(180);

    protected override async Task<ToolOutput> RunAsync(JObject arguments, OpenComputer computer, ToolContext context, CancellationToken cancellationToken)
    {
        var db = context.Services.GetRequiredService<AutobotsDbContext>();
        var integration = await db.Integrations.AsNoTracking().FirstAsync(i => i.Id == integrationId, cancellationToken);
        return await context.Services.GetRequiredService<ComputerMcp>().CallAsync(computer, integration, serverToolName, arguments, cancellationToken);
    }
}

/// <summary>Gives the tools of the computer servers that are attached to a bot.</summary>
public sealed partial class ComputerMcpToolSource(IServiceScopeFactory scopes, SandboxHost host, ILogger<ComputerMcpToolSource> logger) : IBotToolSource
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(10);

    private readonly object _lock = new();
    private readonly Dictionary<Guid, DateTimeOffset> _failedUntil = [];

    public async Task<IReadOnlyList<ITool>> ToolsAsync(Guid botId, bool forRun, CancellationToken cancellationToken)
    {
        if (host.Provider is null)
        {
            return [];
        }

        List<(Guid Id, string Name, JArray? Tools)> attached;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
            var usesComputer = await db.Bots.AsNoTracking().Where(b => b.Id == botId).Select(b => b.UsesComputer).FirstOrDefaultAsync(cancellationToken);
            if (!usesComputer)
            {
                return [];
            }

            attached = (await db.BotIntegrations
                .Where(b => b.BotId == botId)
                .Join(db.Integrations, b => b.IntegrationId, i => i.Id, (_, i) => new { i.Id, i.Name, i.Transport, i.Tools })
                .Where(i => i.Transport == IntegrationCatalog.Computer)
                .OrderBy(i => i.Name).ThenBy(i => i.Id)
                .ToListAsync(cancellationToken)).Select(i => (i.Id, i.Name, i.Tools)).ToList();
        }

        var tools = new List<ITool>();
        var used = new HashSet<string>();
        foreach (var (id, name, saved) in attached)
        {
            var toolList = saved;
            if (toolList is null)
            {
                if (!forRun || IsFailedRecently(id))
                {
                    continue;
                }

                try
                {
                    toolList = await ListAsync(botId, id, cancellationToken);
                }
                catch (Exception e) when (!cancellationToken.IsCancellationRequested)
                {
                    LogUnavailable(logger, id, e);
                    MarkFailed(id);
                    continue;
                }
            }

            foreach (var entry in toolList.OfType<JObject>())
            {
                if ((string?)entry["name"] is not { Length: > 0 } serverToolName)
                {
                    continue;
                }

                var modelName = McpTool.NameFor(name, serverToolName);
                if (!used.Add(modelName))
                {
                    continue;
                }

                var schema = entry["inputSchema"]?.Type == JTokenType.Object ? entry["inputSchema"]!.ToString(Formatting.None) : """{"type":"object"}""";
                tools.Add(new ComputerMcpTool(host, id, serverToolName, new ToolDefinition(modelName, (string?)entry["description"] ?? $"A tool of {name}.", schema)));
            }
        }

        return tools;
    }

    private async Task<JArray> ListAsync(Guid botId, Guid integrationId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var integration = await db.Integrations.AsNoTracking().FirstAsync(i => i.Id == integrationId, cancellationToken);
        var computer = await scope.ServiceProvider.GetRequiredService<ComputerService>().OpenAsync(botId, cancellationToken);
        return await scope.ServiceProvider.GetRequiredService<ComputerMcp>().ListAsync(computer, integration, cancellationToken);
    }

    private bool IsFailedRecently(Guid integrationId)
    {
        lock (_lock)
        {
            return _failedUntil.TryGetValue(integrationId, out var retryAt) && retryAt > DateTimeOffset.UtcNow;
        }
    }

    private void MarkFailed(Guid integrationId)
    {
        lock (_lock)
        {
            _failedUntil[integrationId] = DateTimeOffset.UtcNow.Add(RetryDelay);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The integration {IntegrationId} is not available for a run.")]
    private static partial void LogUnavailable(ILogger logger, Guid integrationId, Exception exception);
}
