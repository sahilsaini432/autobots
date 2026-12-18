using Autobots.Web.Services;

namespace Autobots.Web.Tests;

/// <summary>A fake screen API for the web tests. It records the calls and gives one screen or one error.</summary>
internal sealed class FakeScreenApiClient : IScreenApiClient
{
    public List<string> Calls { get; } = [];

    /// <summary>The screen the API gives, or null when the screen is not available.</summary>
    public ScreenInfo? Screen { get; set; }

    /// <summary>The error the page shows when there is no screen.</summary>
    public string? GetError { get; set; }

    /// <summary>The error a takeover or a release fails with.</summary>
    public string? ChangeError { get; set; }

    /// <summary>True when the computer is off: a get that does not wake it succeeds with no screen.</summary>
    public bool ComputerOff { get; set; }

    public Task<ScreenResult> GetAsync(Guid spaceId, Guid botId, bool wake, CancellationToken cancellationToken)
    {
        Calls.Add($"get {botId} wake={wake}");
        if (!wake && ComputerOff)
        {
            return Task.FromResult(new ScreenResult(true, null, null));
        }

        return Task.FromResult(Screen is not null
            ? new ScreenResult(true, Screen, null)
            : new ScreenResult(false, null, GetError ?? "This screen is not available."));
    }

    public Task<ScreenResult> TakeoverAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken)
    {
        Calls.Add($"takeover {botId}");
        return ChangeAsync();
    }

    public Task<ScreenResult> TerminalAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken)
    {
        Calls.Add($"terminal {botId}");
        return ChangeAsync();
    }

    public Task<ScreenResult> ReleaseAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken)
    {
        Calls.Add($"release {botId}");
        return ChangeAsync();
    }

    public Task RenewAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken)
    {
        Calls.Add($"renew {botId}");
        return Task.CompletedTask;
    }

    private Task<ScreenResult> ChangeAsync() =>
        Task.FromResult(ChangeError is not null
            ? new ScreenResult(false, null, ChangeError)
            : Screen is not null
                ? new ScreenResult(true, Screen, null)
                : new ScreenResult(false, null, "This screen is not available."));
}
