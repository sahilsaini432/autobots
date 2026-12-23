using System.Text;
using System.Text.Json;
using Autobots.Agent.Integrations;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using Newtonsoft.Json.Linq;

namespace Autobots.Agent.Tools;

/// <summary>One tool of an MCP server. The model sees it as <c>&lt;integration&gt;__&lt;tool&gt;</c>.</summary>
public sealed class McpTool(McpConnections connections, Guid integrationId, string serverToolName, ToolDefinition definition) : ITool
{
    public const int MaxNameChars = 64;

    public ToolDefinition Definition => definition;

    public bool IsAvailable => true;

    public async Task<ToolOutput> RunAsync(JObject arguments, ToolContext context, CancellationToken cancellationToken)
    {
        McpSession session;
        try
        {
            session = await connections.GetAsync(integrationId, cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new ToolInputException($"The integration is not reachable. {McpConnections.Describe(e)}");
        }

        var values = JsonSerializer.Deserialize<Dictionary<string, object?>>(arguments.ToString()) ?? [];
        var result = await session.Client.CallToolAsync(serverToolName, values, cancellationToken: cancellationToken);
        var text = FormatContent(result.Content.Select(block => (block.Type, block is TextContentBlock t ? t.Text : null)));

        if (result.IsError == true)
        {
            throw new ToolInputException(text.Length > 0 ? text : "The tool failed.");
        }

        return text;
    }

    /// <summary>The name that the model sees. It has only letters, digits, <c>_</c> and <c>-</c>, and at most 64 characters.</summary>
    public static string NameFor(string integrationSlug, string serverToolName)
    {
        var tool = Sanitize(serverToolName);
        var slug = Sanitize(integrationSlug);
        slug = slug[..Math.Min(slug.Length, 20)];
        var name = $"{slug}__{tool}";
        return name.Length <= MaxNameChars ? name : name[..MaxNameChars];
    }

    /// <summary>Joins text blocks with a new line. A block with no text shows as <c>[type content]</c>.</summary>
    public static string FormatContent(IEnumerable<(string Type, string? Text)> blocks)
    {
        var text = new StringBuilder();
        foreach (var (type, blockText) in blocks)
        {
            if (text.Length > 0)
            {
                text.Append('\n');
            }

            text.Append(blockText ?? $"[{type} content]");
        }

        return text.ToString();
    }

    private static string Sanitize(string text) =>
        new([.. text.Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '_')]);
}

/// <summary>Gives the MCP tools of the integrations that are attached to a bot.</summary>
public sealed partial class McpToolSource(IServiceScopeFactory scopes, McpConnections connections, Microsoft.Extensions.Logging.ILogger<McpToolSource> logger) : IBotToolSource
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
                .Where(i => i.Transport == IntegrationCatalog.Http || i.Transport == IntegrationCatalog.Stdio)
                .OrderBy(i => i.Name).ThenBy(i => i.Id)
                .ToListAsync(cancellationToken)).Select(i => (i.Id, i.Name)).ToList();
        }

        var tools = new List<ITool>();
        var used = new HashSet<string>();
        foreach (var (id, name) in attached)
        {
            McpSession session;
            try
            {
                session = await connections.GetAsync(id, cancellationToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // A server that is down must not stop the run. The bot works with the tools that it has.
                LogUnavailable(logger, id, e);
                continue;
            }

            foreach (var tool in session.Tools)
            {
                var modelName = McpTool.NameFor(name, tool.Name);
                if (!used.Add(modelName))
                {
                    continue;
                }

                var schema = tool.JsonSchema.ValueKind == JsonValueKind.Object ? tool.JsonSchema.GetRawText() : """{"type":"object"}""";
                tools.Add(new McpTool(connections, id, tool.Name, new ToolDefinition(modelName, tool.Description ?? $"A tool of {name}.", schema)));
            }
        }

        return tools;
    }

    [Microsoft.Extensions.Logging.LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "The integration {IntegrationId} is not available for a run.")]
    private static partial void LogUnavailable(Microsoft.Extensions.Logging.ILogger logger, Guid integrationId, Exception e);
}
