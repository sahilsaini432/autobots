using Microsoft.Extensions.Logging;

namespace Autobots.Supervisor;

/// <summary>A request the caller got wrong. The supervisor answers it with 400.</summary>
public sealed class ScreenRequestException(string message) : Exception(message);

/// <summary>A screen is refused while a team computer reached its screen limit.</summary>
public sealed class ScreenLimitException(int limit) : Exception($"All {limit} Team Computer screens are in use (SANDBOX_TEAM_SCREEN_LIMIT)")
{
    public int Limit { get; } = limit;
}

/// <summary>
/// The screens of the computers: one bot, one X display, one browser profile. A screen starts
/// when the first tool or viewer asks for it and closes after 30 minutes without use, as
/// <c>docs/computer-runtime.md</c> describes. The browser profile stays in the workspace.
/// </summary>
public sealed class ScreenService(ExecService exec, SupervisorOptions options, TimeProvider time, ILogger<ScreenService> logger) : IDisposable
{
    /// <summary>A screen that nothing used for this time is closed.</summary>
    public static readonly TimeSpan IdleClose = TimeSpan.FromMinutes(30);

    private const int EnsureTimeoutMs = 90_000;
    private const int ActionTimeoutMs = 20_000;

    /// <summary>The first display of a bot screen. Display :1 belongs to the computer itself.</summary>
    private const int FirstDisplay = 2;

    private static readonly string[] ScrollButtons = ["4", "5", "6", "7"]; // up, down, left, right
    private static readonly string[] ScrollDirections = ["up", "down", "left", "right"];

    private readonly KeyedLock _lock = new();
    private readonly Dictionary<string, Dictionary<string, Screen>> _screens = new(StringComparer.Ordinal);

    private sealed record Screen(string ScreenId, Guid BotId, int Index, DateTimeOffset LastTouchedAt);

    public async Task<IReadOnlyList<ScreenInfo>> ListAsync(string computer, CancellationToken cancellationToken)
    {
        lock (_screens)
        {
            if (!_screens.TryGetValue(computer, out var screens))
            {
                return [];
            }

            return [.. screens.Values
                .OrderBy(s => s.Index)
                .Select(s => new ScreenInfo(s.ScreenId, s.BotId, DisplayOf(s.Index), "running"))];
        }
    }

    /// <summary>
    /// Makes the screen of a bot: an X display, a window manager and the browser of the bot
    /// profile. When the bot already has a screen, the call only refreshes its last use time.
    /// </summary>
    public async Task<ScreenInfo> EnsureAsync(string computer, Guid botId, CancellationToken cancellationToken)
    {
        return await _lock.RunAsync(computer, async () =>
        {
            var screens = ScreensOf(computer);
            var existing = screens.Values.FirstOrDefault(s => s.BotId == botId);
            if (existing is not null)
            {
                Touch(screens, existing.ScreenId);
                return InfoOf(existing);
            }

            if (options.TeamScreenLimit > 0 && screens.Count >= options.TeamScreenLimit)
            {
                throw new ScreenLimitException(options.TeamScreenLimit);
            }

            var index = FirstFreeIndex(screens);
            var screen = new Screen(Guid.NewGuid().ToString("N"), botId, index, time.GetUtcNow());
            var result = await RunAsync(computer, ScreenScripts.Ensure(DisplayOf(index), ProfileOf(botId)), EnsureTimeoutMs, cancellationToken);
            if (result.ExitCode != 0)
            {
                throw new InvalidOperationException($"The screen did not start. {result.Stderr}".Trim());
            }

            screens[screen.ScreenId] = screen;
            logger.LogInformation("Started screen {ScreenId} of computer {Computer} for bot {BotId}.", screen.ScreenId, computer, botId);
            return InfoOf(screen);
        });
    }

    /// <summary>Closes the screen: the browser, the window manager and the display go away. The profile stays.</summary>
    public async Task ReleaseAsync(string computer, string screenId, CancellationToken cancellationToken)
    {
        await _lock.RunAsync(computer, async () =>
        {
            var screens = ScreensOf(computer);
            if (!screens.TryGetValue(screenId, out var screen))
            {
                return;
            }

            await RunAsync(computer, ScreenScripts.Teardown(DisplayOf(screen.Index), ProfileOf(screen.BotId)), ActionTimeoutMs, cancellationToken);
            screens.Remove(screenId);
            logger.LogInformation("Closed screen {ScreenId} of computer {Computer}.", screenId, computer);
        });
    }

    public async Task<ScreenshotResponse> ScreenshotAsync(string computer, string screenId, CancellationToken cancellationToken)
    {
        var screen = Require(computer, screenId);
        Touch(computer, screenId);
        var result = await RunAsync(computer, ScreenScripts.Screenshot(DisplayOf(screen.Index)), ActionTimeoutMs, cancellationToken);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"The screenshot failed. {result.Stderr}".Trim());
        }

        var lines = result.Stdout.Split('\n', 2);
        var size = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length < 2 || size.Length != 2 || !int.TryParse(size[0], out var width) || !int.TryParse(size[1], out var height))
        {
            throw new InvalidOperationException("The screenshot returned no image.");
        }

        return new ScreenshotResponse(lines[1].Trim(), width, height);
    }

    /// <summary>Runs one input action on the screen: click, type, scroll or key.</summary>
    public async Task ActAsync(string computer, string screenId, ScreenActionRequest action, CancellationToken cancellationToken)
    {
        var screen = Require(computer, screenId);
        Touch(computer, screenId);
        var script = ScreenScripts.Action(DisplayOf(screen.Index), action);
        var result = await RunAsync(computer, script, ActionTimeoutMs, cancellationToken);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"The action failed. {result.Stderr}".Trim());
        }
    }

    /// <summary>Closes the screens that nothing used for <see cref="IdleClose"/>. Returns the count.</summary>
    public async Task<int> CloseIdleScreensAsync(CancellationToken cancellationToken)
    {
        var idle = new List<(string Computer, string ScreenId)>();
        lock (_screens)
        {
            foreach (var (computer, screens) in _screens)
            {
                foreach (var screen in screens.Values.Where(s => time.GetUtcNow() - s.LastTouchedAt >= IdleClose))
                {
                    idle.Add((computer, screen.ScreenId));
                }
            }
        }

        var closed = 0;
        foreach (var (computer, screenId) in idle)
        {
            try
            {
                await ReleaseAsync(computer, screenId, cancellationToken);
                closed++;
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException or OperationCanceledException)
            {
                logger.LogWarning(exception, "Could not close the idle screen {ScreenId} of {Computer}.", screenId, computer);
            }
        }

        return closed;
    }

    private Dictionary<string, Screen> ScreensOf(string computer)
    {
        lock (_screens)
        {
            if (!_screens.TryGetValue(computer, out var screens))
            {
                screens = new Dictionary<string, Screen>(StringComparer.Ordinal);
                _screens[computer] = screens;
            }

            return screens;
        }
    }

    private Screen Require(string computer, string screenId)
    {
        lock (_screens)
        {
            return _screens.TryGetValue(computer, out var screens) && screens.TryGetValue(screenId, out var screen)
                ? screen
                : throw new KeyNotFoundException($"The computer {computer} has no screen {screenId}.");
        }
    }

    private void Touch(string computer, string screenId)
    {
        lock (_screens)
        {
            if (_screens.TryGetValue(computer, out var screens))
            {
                Touch(screens, screenId);
            }
        }
    }

    private void Touch(Dictionary<string, Screen> screens, string screenId)
    {
        lock (_screens)
        {
            if (screens.TryGetValue(screenId, out var screen))
            {
                screens[screenId] = screen with { LastTouchedAt = time.GetUtcNow() };
            }
        }
    }

    private static int FirstFreeIndex(Dictionary<string, Screen> screens)
    {
        var used = screens.Values.Select(s => s.Index).ToHashSet();
        var index = 0;
        while (used.Contains(index))
        {
            index++;
        }

        return index;
    }

    private static int DisplayOf(int index) => FirstDisplay + index;

    private static ScreenInfo InfoOf(Screen screen) => new(screen.ScreenId, screen.BotId, DisplayOf(screen.Index), "running");

    private Task<ExecResponse> RunAsync(string computer, string script, int timeoutMs, CancellationToken cancellationToken) =>
        exec.ExecAsync(computer, new ExecRequest(["sh", "-c", script], null, options.WorkspacePath, timeoutMs), cancellationToken);

    public void Dispose() => _lock.Dispose();

    private string ProfileOf(Guid botId) => $"{options.WorkspacePath}/.browser-profiles/{botId:D}";
}
