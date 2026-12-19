namespace Autobots.Web.Services;

/// <summary>The capability URL of a bot screen and whether it carries control.</summary>
public sealed record ScreenInfo(bool Interactive, string Url);

/// <summary>A screen call result: the URL of the screen, or the error of the API.</summary>
public sealed record ScreenResult(bool Succeeded, ScreenInfo? Screen, string? Error);

/// <summary>The web reaches the screen API only through this interface, so tests can use a fake.</summary>
public interface IScreenApiClient
{
    /// <summary>The URL of the screen: the control URL when the account holds the lease, else the view URL.</summary>
    /// <param name="wake">False never starts a stopped computer: the result then succeeds with no screen.</param>
    Task<ScreenResult> GetAsync(Guid spaceId, Guid botId, bool wake, CancellationToken cancellationToken);

    Task<ScreenResult> TakeoverAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken);

    /// <summary>Starts a shell on the computer. Only the holder of the control lease gets one.</summary>
    Task<ScreenResult> TerminalAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken);

    Task<ScreenResult> ReleaseAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken);

    /// <summary>Renews the control lease of the account. A missed heartbeat renews nothing.</summary>
    Task RenewAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken);
}
