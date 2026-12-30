using System.Text.Json.Serialization;

namespace Autobots.Supervisor;

/// <summary>The body of <c>POST /computers</c>. The AppHost sends it when a bot needs a computer.</summary>
/// <param name="ComputerId">The id of the computer row. It names the workspace volume.</param>
/// <param name="SpaceId">The space of the computer. It goes in the labels.</param>
/// <param name="BotId">The bot of a private computer, or null for a team computer.</param>
/// <param name="Name">The container name. It shows in the Aspire dashboard.</param>
/// <param name="Scope"><c>team</c> or <c>private</c>.</param>
/// <param name="Image">The image that the bot was made with, or null for the default image.</param>
public sealed record ComputerCreateRequest(Guid ComputerId, Guid SpaceId, Guid? BotId, string Name, string Scope, string? Image = null);

/// <summary>The state of one computer.</summary>
public sealed record ComputerInfo(string Name, string State);

/// <summary>The body of <c>POST /computers/{name}/exec</c>.</summary>
/// <param name="Command">The program and its arguments.</param>
/// <param name="Environment">Extra environment of the command, or null.</param>
/// <param name="WorkingDirectory">The folder the command starts in. Empty means the workspace.</param>
/// <param name="TimeoutMs">Stops the command after this time, or null for no limit.</param>
public sealed record ExecRequest(IReadOnlyList<string> Command, Dictionary<string, string>? Environment, string? WorkingDirectory, int? TimeoutMs);

/// <summary>The result of one command.</summary>
public sealed record ExecResponse(int ExitCode, string Stdout, string Stderr);

/// <summary>The body of <c>POST /computers/{name}/screens</c>.</summary>
public sealed record ScreenEnsureRequest(Guid BotId);

/// <summary>One screen of a computer: one bot, one X display, one browser profile.</summary>
public sealed record ScreenInfo(string ScreenId, Guid BotId, int Display, string State);

/// <summary>The body of <c>POST /computers/{name}/screens/{screenId}/action</c>.</summary>
/// <param name="Kind"><c>click</c>, <c>type</c>, <c>scroll</c> or <c>key</c>.</param>
/// <param name="X">The x point of a click, or null.</param>
/// <param name="Y">The y point of a click, or null.</param>
/// <param name="Button"><c>left</c> or <c>right</c> for a click.</param>
/// <param name="Text">The text to type.</param>
/// <param name="Key">The key to press.</param>
/// <param name="Direction"><c>up</c>, <c>down</c>, <c>left</c> or <c>right</c> for a scroll.</param>
/// <param name="Amount">The number of scroll steps, 1 to 20.</param>
public sealed record ScreenActionRequest(
    string Kind,
    int? X = null,
    int? Y = null,
    string? Button = null,
    string? Text = null,
    string? Key = null,
    string? Direction = null,
    int? Amount = null);

/// <summary>A screenshot of one screen as base64 PNG.</summary>
public sealed record ScreenshotResponse(string Image, int Width, int Height);

/// <summary>The body of <c>POST /computers/{name}/screens/{screenId}/mode</c>.</summary>
/// <param name="Interactive">True takes control of the screen; false gives it back.</param>
/// <param name="ControlToken">The token of the control lease. A give back stops the control only when the token matches.</param>
public sealed record ScreenModeRequest(bool Interactive, string? ControlToken = null);

/// <summary>The body of <c>POST /computers/{name}/screens/{screenId}/terminal</c>.</summary>
/// <param name="ControlToken">The token of the control lease that holds the screen.</param>
public sealed record ScreenTerminalRequest(string? ControlToken);

/// <summary>The URL of a screen with its capability token: the view token or the control token.</summary>
public sealed record ScreenModeResponse(string Url);

/// <summary>The error body of a failed request.</summary>
public sealed record ErrorResponse(string Error);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ComputerCreateRequest))]
[JsonSerializable(typeof(ComputerInfo))]
[JsonSerializable(typeof(ExecRequest))]
[JsonSerializable(typeof(ExecResponse))]
[JsonSerializable(typeof(ScreenEnsureRequest))]
[JsonSerializable(typeof(ScreenInfo))]
[JsonSerializable(typeof(ScreenActionRequest))]
[JsonSerializable(typeof(ScreenshotResponse))]
[JsonSerializable(typeof(ScreenModeRequest))]
[JsonSerializable(typeof(ScreenTerminalRequest))]
[JsonSerializable(typeof(ScreenModeResponse))]
[JsonSerializable(typeof(ErrorResponse))]
[JsonSerializable(typeof(ScreenInfo[]))]
internal sealed partial class SupervisorJsonContext : JsonSerializerContext;
