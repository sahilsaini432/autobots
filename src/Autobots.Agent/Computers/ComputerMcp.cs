using System.Text;
using Autobots.Agent.Integrations;
using Autobots.Agent.Tools;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Autobots.Models;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Autobots.Agent.Computers;

/// <summary>Runs an MCP server in the computer of a bot through the embedded bridge.</summary>
public sealed class ComputerMcp(AutobotsDbContext db, SecretProtector protector)
{
    public const int TimeoutSeconds = 120;

    private static readonly string Script = ReadScript();

    /// <summary>Lists the tools of a server and saves them in <see cref="Integration.Tools"/>.</summary>
    public async Task<JArray> ListAsync(OpenComputer computer, Integration integration, CancellationToken cancellationToken)
    {
        var parsed = await RunAsync(computer, integration, "list", null, null, cancellationToken);
        if (parsed["tools"] is not JArray tools)
        {
            throw new ToolInputException("The server returned a bad result.");
        }

        var config = McpServerConfig.Read(integration, protector);
        var saved = new JArray();
        foreach (var tool in tools.OfType<JObject>())
        {
            var entry = new JObject();
            foreach (var field in new[] { "name", "description", "inputSchema" })
            {
                if (tool[field] is { } value)
                {
                    entry[field] = field == "description" && value is JValue { Type: JTokenType.String } description && description.Value is string descriptionText
                        ? BotSecrets.Redact(descriptionText, config.Env.Values)
                        : value.DeepClone();
                }
            }

            saved.Add(entry);
        }

        var row = await db.Integrations.FirstAsync(i => i.Id == integration.Id, cancellationToken);
        row.Tools = saved;
        await db.SaveChangesAsync(cancellationToken);
        return saved;
    }

    /// <summary>Calls one tool of a server and returns its text. An error of the tool gives a <see cref="ToolInputException"/>.</summary>
    public async Task<string> CallAsync(OpenComputer computer, Integration integration, string tool, JObject arguments, CancellationToken cancellationToken)
    {
        var parsed = await RunAsync(computer, integration, "call", tool, arguments, cancellationToken);
        var config = McpServerConfig.Read(integration, protector);
        var text = BotSecrets.Redact(McpTool.FormatContent((parsed["content"] as JArray ?? []).OfType<JObject>().Select(block => ((string?)block["type"] ?? "", (string?)block["type"] == "text" ? (string?)block["text"] : null))), config.Env.Values);
        if (parsed["isError"] is JValue { Type: JTokenType.Boolean } flag && flag.Value is true)
        {
            throw new ToolInputException(text.Length > 0 ? text : "The tool failed.");
        }

        return text;
    }

    private async Task<JObject> RunAsync(OpenComputer computer, Integration integration, string kind, string? tool, JObject? arguments, CancellationToken cancellationToken)
    {
        var config = McpServerConfig.Read(integration, protector);
        if (string.IsNullOrEmpty(config.Command))
        {
            throw new ToolInputException("The server has no command.");
        }

        var requestPath = $"/tmp/autobots/mcp/req-{Guid.NewGuid()}.json";
        var request = new JObject
        {
            ["id"] = integration.Id.ToString(),
            ["stamp"] = ComputerServers.StampOf(integration),
            ["command"] = config.Command,
            ["args"] = new JArray(config.Args),
            ["timeout"] = TimeoutSeconds,
            ["tool"] = tool is null ? JValue.CreateNull() : JToken.FromObject(tool),
            ["arguments"] = arguments is null ? new JObject() : arguments.DeepClone(),
        };
        Dictionary<string, string>? environment = config.Env.Count == 0 ? null : new Dictionary<string, string>(config.Env, StringComparer.Ordinal);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(TimeoutSeconds + 15));
        try
        {
            await SandboxFiles.WriteBytesAsync(computer.Provider, computer.Handle, requestPath, Encoding.UTF8.GetBytes(request.ToString(Formatting.None)), timeout.Token);
            var result = await computer.Provider.ExecAsync(computer.Handle, ["python3", "-I", "-c", Script, kind, requestPath], environment, timeout.Token);
            return ParseResult(result, config);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ToolInputException("The MCP server did not answer in time.");
        }
    }

    private static JObject ParseResult(ExecResult result, McpServerConfig config)
    {
        JObject? parsed = null;
        if (!string.IsNullOrWhiteSpace(result.Output))
        {
            try
            {
                parsed = JObject.Parse(result.Output.Trim());
            }
            catch (JsonException)
            {
                parsed = null;
            }
        }

        if (parsed?["error"] is JValue { Type: JTokenType.String } error && error.Value is string text && text.Length > 0)
        {
            throw new ToolInputException(BotSecrets.Redact(text, config.Env.Values));
        }

        if (result.ExitCode != 0)
        {
            var detail = !string.IsNullOrWhiteSpace(result.Error) ? result.Error.Trim() : !string.IsNullOrWhiteSpace(result.Output) ? result.Output.Trim() : "";
            throw new ToolInputException(detail.Length > 0 ? BotSecrets.Redact(detail, config.Env.Values) : $"The MCP server failed with exit code {result.ExitCode}.");
        }

        return parsed ?? throw new ToolInputException("The MCP server returned a bad result.");
    }

    private static string ReadScript()
    {
        using var stream = typeof(ComputerMcp).Assembly.GetManifestResourceStream("mcp-bridge.py")
            ?? throw new InvalidOperationException("The bridge program is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
