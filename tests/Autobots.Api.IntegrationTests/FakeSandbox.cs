using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Autobots.Agent.Computers;
using Autobots.Agent.Skills;

namespace Autobots.Api.IntegrationTests;

/// <summary>A computer in memory. It knows the few commands that the tools send, so no Docker is needed.</summary>
internal sealed class FakeSandbox : ISandboxProvider, IScreenProvider
{
    private readonly object _lock = new();
    private readonly Dictionary<string, byte[]> _files = [];
    private readonly Dictionary<Guid, FakeScreen> _screens = [];
    private readonly Dictionary<string, string> _setupSkills = [];
    private readonly Dictionary<string, string> _setupPackages = [];
    private readonly Dictionary<string, string> _setupServers = [];
    private int _nextDisplay = 2;

    /// <summary>The skills the setup script has applied, as slug to id.</summary>
    public Dictionary<string, string> SetupSkills => _setupSkills;

    /// <summary>The package text of each applied skill, as slug to text.</summary>
    public Dictionary<string, string> SetupPackages => _setupPackages;

    /// <summary>The servers the setup script has applied, as slug to spec entry text.</summary>
    public Dictionary<string, string> SetupServers => _setupServers;

    /// <summary>Slugs that report a conflict once on <c>apply</c> and then install normally.</summary>
    public HashSet<string> SetupConflictOnce { get; } = [];

    /// <summary>When true, the setup script fails on <c>apply</c>.</summary>
    public bool SetupApplyFails { get; set; }

    /// <summary>The tools that the bridge returns for <c>list</c>.</summary>
    public JsonArray McpTools { get; set; } = [];

    /// <summary>The bridge answers for <c>call</c>, by tool name.</summary>
    public Dictionary<string, JsonObject> McpAnswers { get; set; } = [];

    /// <summary>When true, the start of a computer ends with an <see cref="OperationCanceledException"/>.</summary>
    public bool EnsureRunningCancels { get; set; }

    /// <summary>When true, the bridge fails on <c>list</c>.</summary>
    public bool McpListFails { get; set; }

    /// <summary>The error text that the bridge gives when <c>list</c> fails.</summary>
    public string McpListError { get; set; } = "The server stopped at its start.";

    /// <summary>The bridge kinds that ran, in order: <c>list</c> or <c>call</c>.</summary>
    public List<string> McpCommands { get; } = [];

    /// <summary>The request files that the bridge read, in order.</summary>
    public List<JsonObject> McpRequests { get; } = [];

    /// <summary>The environment of each bridge command, in order.</summary>
    public List<Dictionary<string, string>> McpEnvironments { get; } = [];

    /// <summary>The bytes the screenshot tool gives. A tiny valid PNG.</summary>
    public byte[] Screenshot { get; set; } = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    public string Id => "fake";

    public IReadOnlyList<string> Images { get; } = ["registry.test/bots/computer:latest", "registry.test/bots/computer-basic:latest"];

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
            _setupSkills.Clear();
            _setupPackages.Clear();
            _setupServers.Clear();
            SetupConflictOnce.Clear();
            SetupApplyFails = false;
            EnsureRunningCancels = false;
            McpTools = [];
            McpAnswers.Clear();
            McpListFails = false;
            McpListError = "The server stopped at its start.";
            McpCommands.Clear();
            McpRequests.Clear();
            McpEnvironments.Clear();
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
        if (EnsureRunningCancels)
        {
            throw new OperationCanceledException();
        }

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

            return Task.FromResult(Run(command, environment));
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

    private ExecResult Run(IReadOnlyList<string> command, IReadOnlyDictionary<string, string>? environment)
    {
        // rm -f -- <path>: the pack cleanup of install_skill removes only the zip.
        if (command[0] == "rm" && command.Count == 4 && command[1] == "-f" && command[2] == "--")
        {
            _files.Remove(command[3]);
            return new ExecResult(0, "", "");
        }

        // mcp-bridge.py: python3 -I -c <script> list | call <request path>
        if (command[0] == "python3" && command.Count >= 6 && command[1] == "-I" && command[2] == "-c" && command[4] is "list" or "call")
        {
            return Bridge(command[4], command[5], environment);
        }

        // computer-setup.py: python3 -I -c <script> state | apply <spec path>
        if (command[0] == "python3" && command.Count >= 5 && command[1] == "-I" && command[2] == "-c")
        {
            if (command.Count >= 6 && command[3].Contains("zipfile.ZipFile", StringComparison.Ordinal))
            {
                return PackFolder(command[4], command[5],
                    command.Count > 6 && int.TryParse(command[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out var maxFile) ? maxFile : SkillPackage.MaxFileBytes,
                    command.Count > 7 && int.TryParse(command[7], NumberStyles.Integer, CultureInfo.InvariantCulture, out var maxTotal) ? maxTotal : SkillPackage.MaxTotalBytes);
            }

            return command[4] switch
            {
                "state" => SetupState(),
                "apply" => ApplySetup(command[5]),
                _ => new ExecResult(1, "", "unknown command\n"),
            };
        }

        // shell tool: timeout -k 2 <seconds> sh -c <log line><command> [sh <folder>]
        if (command[0] == "timeout")
        {
            var script = Unlogged(command[6]);
            return script.StartsWith("uname", StringComparison.Ordinal) ? new ExecResult(0, "Linux fake 6.1.0 x86_64\n", "")
                : script.StartsWith("echo ", StringComparison.Ordinal) ? new ExecResult(0, Expand(script[5..], environment) + "\n", "")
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

            if (script.Contains("base64 -w 0", StringComparison.Ordinal))
            {
                if (!_files.TryGetValue(path, out var bytes))
                {
                    return new ExecResult(1, "", $"wc: {path}: No such file or directory\n");
                }

                var max = command.Count > 5 && int.TryParse(command[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : int.MaxValue;
                if (bytes.Length > max)
                {
                    return new ExecResult(3, "", $"The file has {bytes.Length} bytes. The most is {max}.\n");
                }

                return new ExecResult(0, Convert.ToBase64String(bytes) + "\n", "");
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

    /// <summary>Answers the pack command of install_skill: zips the files below a folder, as the Python script does.</summary>
    private ExecResult PackFolder(string folder, string outPath, int maxFile = SkillPackage.MaxFileBytes, int maxTotal = SkillPackage.MaxTotalBytes)
    {
        var prefix = folder == "." || folder == "./" ? "" : folder.TrimEnd('/') + "/";
        var rawMembers = _files.Where(f => f.Key.StartsWith(prefix, StringComparison.Ordinal)).OrderBy(f => f.Key, StringComparer.Ordinal).ToList();
        if (rawMembers.Count == 0)
        {
            return new ExecResult(1, "", $"The folder {folder} does not exist.\n");
        }

        var members = rawMembers.Where(f => !f.Key[prefix.Length..].Split('/').Any(part => part is ".git" or "node_modules" or "__pycache__")).ToList();
        long total = 0;
        foreach (var member in members)
        {
            if (member.Value.Length > maxFile)
            {
                return new ExecResult(1, "", "A file in the folder is too large.\n");
            }

            total += member.Value.Length;
            if (total > maxTotal)
            {
                return new ExecResult(1, "", "The folder is too large.\n");
            }
        }

        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            foreach (var member in members)
            {
                var entry = archive.CreateEntry(member.Key[prefix.Length..]);
                using var entryStream = entry.Open();
                entryStream.Write(member.Value, 0, member.Value.Length);
            }
        }

        _files[outPath] = stream.ToArray();
        return new ExecResult(0, "", "");
    }

    private ExecResult Bridge(string kind, string requestPath, IReadOnlyDictionary<string, string>? environment)
    {
        McpCommands.Add(kind);
        McpEnvironments.Add(environment is null ? [] : new Dictionary<string, string>(environment));
        if (!_files.TryGetValue(requestPath, out var requestBytes))
        {
            return BridgeError("The request file does not exist.");
        }

        JsonObject request;
        try
        {
            request = JsonNode.Parse(Encoding.UTF8.GetString(requestBytes))!.AsObject();
        }
        catch (JsonException)
        {
            return BridgeError("The request file is not valid JSON.");
        }

        McpRequests.Add(request.DeepClone().AsObject());
        if (kind == "list")
        {
            return McpListFails ? BridgeError(McpListError) : new ExecResult(0, new JsonObject { ["tools"] = McpTools.DeepClone() }.ToJsonString() + "\n", "");
        }

        var tool = request["tool"]?.GetValue<string>() ?? "";
        return McpAnswers.TryGetValue(tool, out var answer)
            ? new ExecResult(0, answer.DeepClone().ToJsonString() + "\n", "")
            : BridgeError($"The tool {tool} does not exist.");
    }

    private static ExecResult BridgeError(string text) => new(1, new JsonObject { ["error"] = text }.ToJsonString() + "\n", "");

    private ExecResult SetupState()
    {
        var skills = new JsonObject();
        foreach (var (slug, id) in _setupSkills)
        {
            skills[slug] = id;
        }

        return new ExecResult(0, new JsonObject { ["skills"] = skills }.ToJsonString() + "\n", "");
    }

    private ExecResult ApplySetup(string specPath)
    {
        if (SetupApplyFails)
        {
            return new ExecResult(1, "", "setup failed\n");
        }

        if (!_files.TryGetValue(specPath, out var specBytes))
        {
            return new ExecResult(1, "", $"cannot read spec: {specPath}\n");
        }

        JsonObject spec;
        try
        {
            spec = JsonNode.Parse(Encoding.UTF8.GetString(specBytes))!.AsObject();
        }
        catch (JsonException)
        {
            return new ExecResult(1, "", "bad spec\n");
        }

        if (spec["skills"] is not JsonArray skills)
        {
            return new ExecResult(1, "", "bad spec\n");
        }

        var wanted = new HashSet<string>(StringComparer.Ordinal);
        var conflicts = new List<string>();
        foreach (var entry in skills)
        {
            if (entry is not JsonObject skill || skill["slug"] is not JsonValue slugValue || skill["slug"]!.GetValueKind() != JsonValueKind.String)
            {
                return new ExecResult(1, "", "bad spec entry\n");
            }

            var slug = slugValue.GetValue<string>();
            var id = skill["id"]?.GetValue<string>();
            if (id is null)
            {
                return new ExecResult(1, "", "bad spec entry\n");
            }

            wanted.Add(slug);
            if (skill["package"] is JsonValue { } packageValue && packageValue.GetValueKind() == JsonValueKind.Null)
            {
                if (_setupSkills.GetValueOrDefault(slug) != id)
                {
                    return new ExecResult(1, "", $"skill {slug} is not installed with this id\n");
                }

                continue;
            }

            if (skill["package"] is not JsonValue packageNode || packageNode.GetValueKind() != JsonValueKind.String)
            {
                return new ExecResult(1, "", "bad spec entry\n");
            }

            if (!_files.TryGetValue(packageNode.GetValue<string>(), out var packageBytes))
            {
                return new ExecResult(1, "", "bad package\n");
            }

            if (SetupConflictOnce.Remove(slug))
            {
                conflicts.Add(slug);
                continue;
            }

            _setupSkills[slug] = id;
            _setupPackages[slug] = Encoding.UTF8.GetString(packageBytes);
        }

        foreach (var slug in _setupSkills.Keys.Where(slug => !wanted.Contains(slug)).ToList())
        {
            _setupSkills.Remove(slug);
            _setupPackages.Remove(slug);
        }

        var wantedServers = new HashSet<string>(StringComparer.Ordinal);
        var serverConflicts = new List<string>();
        if (spec["servers"] is JsonArray servers)
        {
            foreach (var entry in servers)
            {
                if (entry is not JsonObject server || server["slug"] is not JsonValue slugValue || server["slug"]!.GetValueKind() != JsonValueKind.String)
                {
                    return new ExecResult(1, "", "bad server entry\n");
                }

                var slug = slugValue.GetValue<string>();
                wantedServers.Add(slug);
                if (SetupConflictOnce.Remove(slug))
                {
                    serverConflicts.Add(slug);
                    continue;
                }

                _setupServers[slug] = server.ToJsonString();
            }
        }
        else if (spec["servers"] is not null)
        {
            return new ExecResult(1, "", "bad spec\n");
        }

        foreach (var slug in _setupServers.Keys.Where(slug => !wantedServers.Contains(slug)).ToList())
        {
            _setupServers.Remove(slug);
        }

        var output = new JsonObject
        {
            ["conflicts"] = new JsonArray([.. conflicts.Select(s => (JsonNode?)JsonValue.Create(s))]),
            ["serverConflicts"] = new JsonArray([.. serverConflicts.Select(s => (JsonNode?)JsonValue.Create(s))]),
            ["unreadable"] = new JsonArray(),
        };
        return new ExecResult(0, output.ToJsonString() + "\n", "");
    }

    private static string Expand(string text, IReadOnlyDictionary<string, string>? environment)
    {
        var result = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '$' || i + 1 >= text.Length)
            {
                result.Append(text[i]);
                continue;
            }

            if (text[i + 1] == '{')
            {
                var end = text.IndexOf('}', i + 2);
                var hash = end > i + 2 ? text.IndexOf('#', i + 2, end - i - 2) : -1;
                if (hash > i + 2 && environment is not null
                    && environment.TryGetValue(text[(i + 2)..hash], out var stripped)
                    && stripped.StartsWith(text[(hash + 1)..end], StringComparison.Ordinal))
                {
                    result.Append(stripped[text[(hash + 1)..end].Length..]);
                    i = end;
                    continue;
                }
            }
            else if (char.IsLetterOrDigit(text[i + 1]) || text[i + 1] == '_')
            {
                var end = i + 1;
                while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '_'))
                {
                    end++;
                }

                if (environment is not null && environment.TryGetValue(text[(i + 1)..end], out var plain))
                {
                    result.Append(plain);
                    i = end - 1;
                    continue;
                }
            }

            result.Append(text[i]);
        }

        return result.ToString();
    }

    /// <summary>Removes the log line that the shell tool writes to the container stdout before the command.</summary>
    private static string Unlogged(string script)
    {
        const string marker = "|| true; ";
        var split = script.IndexOf(marker, StringComparison.Ordinal);
        return split < 0 ? script : script[(split + marker.Length)..];
    }
}
