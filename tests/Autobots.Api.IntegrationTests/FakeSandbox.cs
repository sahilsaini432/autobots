using System.Text;
using Autobots.Agent.Computers;

namespace Autobots.Api.IntegrationTests;

/// <summary>A computer in memory. It knows the few commands that the tools send, so no Docker is needed.</summary>
internal sealed class FakeSandbox : ISandboxProvider, IScreenProvider
{
    private readonly object _lock = new();
    private readonly Dictionary<string, byte[]> _files = [];
    private readonly Dictionary<Guid, FakeScreen> _screens = [];
    private int _nextDisplay = 2;

    /// <summary>The bytes the screenshot tool gives. A tiny valid PNG.</summary>
    public byte[] Screenshot { get; set; } = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    public string Id => "fake";

    public List<SandboxSpec> Ensured { get; } = [];

    public List<string> Stopped { get; } = [];

    public List<IReadOnlyList<string>> Commands { get; } = [];

    public Dictionary<string, string> LastEnvironment { get; } = [];

    public List<(string Handle, Guid BotId)> EnsuredScreens { get; } = [];

    public List<(string ScreenId, bool Interactive, string? ControlToken)> Modes { get; } = [];

    public List<(string ScreenId, ScreenInput Action)> Actions { get; } = [];

    private sealed record FakeScreen(string ScreenId, Guid BotId, int Display);

    public void Reset()
    {
        lock (_lock)
        {
            _files.Clear();
            _screens.Clear();
            _nextDisplay = 2;
            Ensured.Clear();
            Stopped.Clear();
            Commands.Clear();
            LastEnvironment.Clear();
            EnsuredScreens.Clear();
            Modes.Clear();
            Actions.Clear();
        }
    }

    public Task<string> EnsureRunningAsync(SandboxSpec spec, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            Ensured.Add(spec);
        }

        return Task.FromResult(spec.Name);
    }

    public Task<ExecResult> ExecAsync(string handle, IReadOnlyList<string> command, IReadOnlyDictionary<string, string>? environment, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            Commands.Add(command);
            LastEnvironment.Clear();
            foreach (var pair in environment ?? new Dictionary<string, string>())
            {
                LastEnvironment[pair.Key] = pair.Value;
            }

            return Task.FromResult(Run(command));
        }
    }

    public Task StopAsync(string handle, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            Stopped.Add(handle);
        }

        return Task.CompletedTask;
    }

    public Task DeleteAsync(string handle, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<BotScreen> EnsureScreenAsync(string handle, Guid botId, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            EnsuredScreens.Add((handle, botId));
            if (!_screens.TryGetValue(botId, out var screen))
            {
                screen = new FakeScreen(Guid.NewGuid().ToString("N"), botId, _nextDisplay++);
                _screens[botId] = screen;
            }

            return Task.FromResult(new BotScreen(screen.ScreenId, screen.BotId, screen.Display, "running"));
        }
    }

    public Task<IReadOnlyList<BotScreen>> ListScreensAsync(string handle, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            return Task.FromResult<IReadOnlyList<BotScreen>>([.. _screens.Values.Select(s => new BotScreen(s.ScreenId, s.BotId, s.Display, "running"))]);
        }
    }

    public Task<ScreenShot> ScreenshotAsync(string handle, string screenId, CancellationToken cancellationToken) =>
        Task.FromResult(new ScreenShot(screenId, Screenshot, 1280, 800));

    public Task ActAsync(string handle, string screenId, ScreenInput action, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            Actions.Add((screenId, action));
        }

        return Task.CompletedTask;
    }

    public Task<ScreenUrl> OpenTerminalAsync(string handle, string screenId, string controlToken, CancellationToken cancellationToken) =>
        Task.FromResult(new ScreenUrl($"http://127.0.0.1:6080/embed.html?path=websockify?token=terminal-{controlToken}"));

    public Task<ScreenUrl> SetScreenModeAsync(string handle, string screenId, bool interactive, string? controlToken, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            Modes.Add((screenId, interactive, controlToken));
        }

        // The real gateway URL carries the nested path parameter with the VNC token.
        var token = controlToken ?? "view-token";
        return Task.FromResult(new ScreenUrl($"http://127.0.0.1:6080/embed.html?path=websockify?token={token}"));
    }

    private ExecResult Run(IReadOnlyList<string> command)
    {
        // shell tool: timeout -k 2 <seconds> sh -c <log line><command> [sh <folder>]
        if (command[0] == "timeout")
        {
            var script = Unlogged(command[6]);
            return script.StartsWith("uname", StringComparison.Ordinal) ? new ExecResult(0, "Linux fake 6.1.0 x86_64\n", "")
                : script.StartsWith("echo ", StringComparison.Ordinal) ? new ExecResult(0, script[5..] + "\n", "")
                : script == "fail" ? new ExecResult(3, "", "it failed\n")
                : new ExecResult(127, "", "not found\n");
        }

        // The file helpers: sh -c <script> sh <path> ...
        if (command[0] == "sh")
        {
            var script = command[2];
            var path = command[4];
            if (script.Contains("autobots-part", StringComparison.Ordinal))
            {
                var bytes = Convert.FromBase64String(command[5]);
                _files[path] = command[6] == "1" ? bytes : [.. _files[path], .. bytes];
                return new ExecResult(0, "", "");
            }
        }

        // read_file: awk -v s=<first line> -v n=<most lines> -v m=<most bytes> <program> <path>
        if (command[0] == "awk")
        {
            var path = command[^1];
            if (!_files.TryGetValue(path, out var bytes))
            {
                return new ExecResult(2, "", $"awk: cannot open \"{path}\" (No such file or directory)\n");
            }

            var text = Encoding.UTF8.GetString(bytes);
            var fileLines = text.Length == 0 ? [] : text.Split('\n');
            if (fileLines.Length > 0 && fileLines[^1].Length == 0)
            {
                fileLines = fileLines[..^1];
            }

            var s = int.Parse(command[2][2..]);
            var n = int.Parse(command[4][2..]);
            var output = new StringBuilder();
            var last = "";
            for (var number = s; number < s + n && number <= fileLines.Length; number++)
            {
                output.Append(fileLines[number - 1]).Append('\n');
                last = number.ToString();
            }

            // The last two lines are the number of the last line shown and the number of lines in the file.
            output.Append(last).Append('\n').Append(fileLines.Length).Append('\n');
            return new ExecResult(0, output.ToString(), "");
        }

        if (command[0] == "find")
        {
            var folder = command[1].TrimEnd('/') + "/";
            var lines = _files.Where(f => f.Key.StartsWith(folder, StringComparison.Ordinal) && !f.Key[folder.Length..].Contains('/'))
                .Select(f => $"f\t{f.Value.Length}\t{f.Key[folder.Length..]}\n");
            return new ExecResult(0, string.Concat(lines), "");
        }

        return new ExecResult(127, "", "not found\n");
    }

    /// <summary>Removes the log line that the shell tool writes to the container stdout before the command.</summary>
    private static string Unlogged(string script)
    {
        const string marker = "|| true; ";
        var split = script.IndexOf(marker, StringComparison.Ordinal);
        return split < 0 ? script : script[(split + marker.Length)..];
    }
}
