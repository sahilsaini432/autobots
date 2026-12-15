using Autobots.Agent.Computers;
using Newtonsoft.Json.Linq;

namespace Autobots.Agent.Tools;

/// <summary>
/// Lets the main model hand the screen work to the computer-use model. The run executor runs the
/// nested loop on the computer-use model; this tool never runs through the normal tool path.
/// </summary>
public sealed class EnterComputerModeTool(SandboxHost host) : ITool
{
    public const string ToolName = "enter_computer_mode";

    public ToolDefinition Definition => EnterComputerModeDefinition.Value;

    public bool IsAvailable => host.Provider is IScreenProvider;

    public Task<ToolOutput> RunAsync(JObject arguments, ToolContext context, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Computer mode runs in the run loop, not as a tool call.");
}

/// <summary>
/// The computer-use model calls it to end the nested loop with its summary. The run executor reads
/// the call before it runs any tool, so this method never runs.
/// </summary>
public sealed class LeaveComputerModeTool : ITool
{
    public const string ToolName = "leave_computer_mode";

    public ToolDefinition Definition => LeaveComputerModeDefinition.Value;

    public bool IsAvailable => true;

    public Task<ToolOutput> RunAsync(JObject arguments, ToolContext context, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Computer mode ends in the run loop, not as a tool call.");
}
