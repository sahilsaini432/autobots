namespace Autobots.Agent.Computers;

/// <summary>One screen of a bot on a computer: one X display, one browser profile.</summary>
public sealed record BotScreen(string ScreenId, Guid BotId, int Display, string State);

/// <summary>A screenshot of a screen as PNG bytes.</summary>
public sealed record ScreenShot(string ScreenId, byte[] Image, int Width, int Height);

/// <summary>One input action on a screen: click, type, scroll or key.</summary>
public sealed record ScreenInput(
    string Kind,
    int? X = null,
    int? Y = null,
    string? Button = null,
    string? Text = null,
    string? Key = null,
    string? Direction = null,
    int? Amount = null);

/// <summary>The URL of a screen with its capability token: the view token or the control token.</summary>
public sealed record ScreenUrl(string Url);

/// <summary>
/// The screens of the computers. A provider offers screens when its computers have them.
/// The screen tools and the screen pages use this contract; a provider without screens does not implement it.
/// </summary>
public interface IScreenProvider
{
    /// <summary>Makes the screen of a bot, or refreshes the last use of the screen it already has.</summary>
    Task<BotScreen> EnsureScreenAsync(string handle, Guid botId, CancellationToken cancellationToken);

    /// <summary>The screens of a computer, in display order.</summary>
    Task<IReadOnlyList<BotScreen>> ListScreensAsync(string handle, CancellationToken cancellationToken);

    Task<ScreenShot> ScreenshotAsync(string handle, string screenId, CancellationToken cancellationToken);

    Task ActAsync(string handle, string screenId, ScreenInput action, CancellationToken cancellationToken);

    /// <summary>
    /// Puts a screen into view mode or into control mode and returns its URL with the capability token.
    /// A control request carries the control token of the control lease.
    /// </summary>
    Task<ScreenUrl> SetScreenModeAsync(string handle, string screenId, bool interactive, string? controlToken, CancellationToken cancellationToken);

    /// <summary>
    /// Starts a shell in the workspace for the holder of the control token and returns its gateway
    /// URL. The shell ends when the control ends.
    /// </summary>
    Task<ScreenUrl> OpenTerminalAsync(string handle, string screenId, string controlToken, CancellationToken cancellationToken);
}
