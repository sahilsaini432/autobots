using Autobots.Agent.Integrations;
using Autobots.Auth;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;

namespace Autobots.Agent.Tools;

/// <summary>Installs an MCP server for a bot and attaches it. The person approves each install first.</summary>
public sealed class InstallMcpServerTool : ITool
{
    public ToolDefinition Definition => InstallMcpServerDefinition.Value;

    public bool IsAvailable => true;

    public bool AsksFirst => true;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1822", Justification = "The timeout is a property of the tool interface.")]
    public TimeSpan? Timeout => TimeSpan.FromSeconds(240);

    public async Task<ToolOutput> RunAsync(JObject arguments, ToolContext context, CancellationToken cancellationToken)
    {
        try
        {
            var text = await context.Services.GetRequiredService<IntegrationService>()
                .InstallAsync(context.SpaceId, context.BotId, context.AccountId, arguments, cancellationToken);
            return new ToolOutput(text, ToolsChanged: true);
        }
        catch (ClientException e)
        {
            throw new ToolInputException(e.Message);
        }
    }
}
