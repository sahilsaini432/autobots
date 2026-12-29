using Newtonsoft.Json.Linq;

namespace Autobots.Agent.Tools;

/// <summary>What the model sees of a tool. The text lives in a <c>*.ToolDefinition.cs</c> file.</summary>
/// <param name="ParametersSchema">A JSON schema of the arguments, as text.</param>
public sealed record ToolDefinition(string Name, string Description, string ParametersSchema);

/// <summary>Where a tool call runs. <see cref="Services"/> is a scope that lives as long as the call.</summary>
public sealed record ToolContext(IServiceProvider Services, Guid SpaceId, Guid BotId, Guid ThreadId, Guid AccountId, Guid RunId = default, string CallId = "");

/// <summary>
/// What a tool returns: text for the model, and with it images like a screenshot.
/// An image stays in the call block of the run, so the model reads it as image content beside the text.
/// </summary>
/// <param name="Images">The images of the result, or null. A screenshot is PNG bytes.</param>
/// <param name="ToolsChanged">True when the call changed the tools of the bot. The executor reads the tools again.</param>
public sealed record ToolOutput(string Text, IReadOnlyList<byte[]>? Images = null, bool ToolsChanged = false)
{
    public static implicit operator ToolOutput(string text) => new(text);
}

/// <summary>A tool that a bot can call. The tool returns text that goes back to the model, and images with it.</summary>
public interface ITool
{
    ToolDefinition Definition { get; }

    /// <summary>False when the tool needs a setup that is missing. The model does not see such a tool.</summary>
    bool IsAvailable { get; }

    /// <summary>True when a person decides before each call. A setting for the bot can turn this off.</summary>
    bool AsksFirst => false;

    /// <summary>The time limit of one call. Null uses the default of the run.</summary>
    TimeSpan? Timeout => null;

    Task<ToolOutput> RunAsync(JObject arguments, ToolContext context, CancellationToken cancellationToken);
}

/// <summary>The arguments of a call are not valid. The text goes to the model, so it can correct the call.</summary>
public sealed class ToolInputException(string message) : Exception(message);

/// <summary>Marks a tool that needs a computer. A bot without a computer does not get these tools.</summary>
public interface IComputerTool : ITool;

/// <summary>Gives tools that depend on the bot, for example the tools of its integrations.</summary>
public interface IBotToolSource
{
    /// <param name="forRun">True for a run. A page view passes false, so a source never starts work for a page view.</param>
    Task<IReadOnlyList<ITool>> ToolsAsync(Guid botId, bool forRun, CancellationToken cancellationToken);
}

/// <summary>All tools of the process.</summary>
public sealed class ToolRegistry(IEnumerable<ITool> tools, IEnumerable<IBotToolSource> sources)
{
    private readonly List<ITool> _tools = [.. tools];
    private readonly List<IBotToolSource> _sources = [.. sources];

    /// <summary>
    /// The tools that the model can use for one bot: the tools of the process and the tools of its integrations.
    /// A bot without a computer gets no computer tools.
    /// </summary>
    public async Task<IReadOnlyList<ITool>> ForBotAsync(Guid botId, bool usesComputer, bool forRun, CancellationToken cancellationToken)
    {
        List<ITool> all = [.. Available.Where(t => usesComputer || t is not IComputerTool)];
        foreach (var source in _sources)
        {
            all.AddRange(await source.ToolsAsync(botId, forRun, cancellationToken));
        }

        return all;
    }

    /// <summary>The tools that the model can use.</summary>
    public IReadOnlyList<ITool> Available => [.. _tools.Where(t => t.IsAvailable)];

    /// <summary>All tools, also those that are off. The bot settings list them.</summary>
    public IReadOnlyList<ITool> All => _tools;

    public ITool? Find(string name) => _tools.FirstOrDefault(t => t.Definition.Name == name && t.IsAvailable);
}
