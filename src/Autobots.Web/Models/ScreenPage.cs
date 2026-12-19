namespace Autobots.Web.Models;

/// <param name="BotId">The bot whose screen the page shows.</param>
/// <param name="Url">The capability URL of the screen, or null when the screen is not available.</param>
/// <param name="Interactive">True when the URL carries control.</param>
/// <param name="Error">Why the page shows no screen, when it has none.</param>
/// <param name="ShellTab">True when the page shows the shell tab instead of the screen.</param>
public sealed record ScreenPage(Guid BotId, string? Url, bool Interactive, string? Error, bool ShellTab = false);
