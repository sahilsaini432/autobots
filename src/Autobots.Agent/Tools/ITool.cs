using Newtonsoft.Json.Linq;

namespace Autobots.Agent.Tools;

/// <summary>What the model sees of a tool. The text lives in a <c>*.ToolDefinition.cs</c> file.</summary>
/// <param name="ParametersSchema">A JSON schema of the arguments, as text.</param>
public sealed record ToolDefinition(string Name, string Description, string ParametersSchema);

/// <summary>Where a tool call runs. <see cref="Services"/> is a scope that lives as long as the call.</summary>
public sealed record ToolContext(IServiceProvider Services, Guid SpaceId, Guid BotId, Guid ThreadId, Guid AccountId);

/// <summary>A tool that a bot can call. The tool returns text that goes back to the model.</summary>
public interface ITool
{
    ToolDefinition Definition { get; }

    /// <summary>False when the tool needs a setup that is missing. The model does not see such a tool.</summary>
    bool IsAvailable { get; }

    Task<string> RunAsync(JObject arguments, ToolContext context, CancellationToken cancellationToken);
}

/// <summary>The arguments of a call are not valid. The text goes to the model, so it can correct the call.</summary>
public sealed class ToolInputException(string message) : Exception(message);

/// <summary>All tools of the process.</summary>
public sealed class ToolRegistry(IEnumerable<ITool> tools)
{
    private readonly List<ITool> _tools = [.. tools];

    /// <summary>The tools that the model can use.</summary>
    public IReadOnlyList<ITool> Available => [.. _tools.Where(t => t.IsAvailable)];

    /// <summary>All tools, also those that are off. The bot settings list them.</summary>
    public IReadOnlyList<ITool> All => _tools;

    public ITool? Find(string name) => _tools.FirstOrDefault(t => t.Definition.Name == name && t.IsAvailable);
}
