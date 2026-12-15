using System.Text;
using Autobots.Agent.Computers;

namespace Autobots.Api.IntegrationTests;

/// <summary>A computer in memory. It knows the few commands that the tools send, so no Docker is needed.</summary>
internal sealed class FakeSandbox : ISandboxProvider
{
    private readonly object _lock = new();
    private readonly Dictionary<string, byte[]> _files = [];

    public string Id => "fake";

    public List<SandboxSpec> Ensured { get; } = [];

    public List<string> Stopped { get; } = [];

    public List<IReadOnlyList<string>> Commands { get; } = [];

    public Dictionary<string, string> LastEnvironment { get; } = [];

    public void Reset()
    {
        lock (_lock)
        {
            _files.Clear();
            Ensured.Clear();
            Stopped.Clear();
            Commands.Clear();
            LastEnvironment.Clear();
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

    private ExecResult Run(IReadOnlyList<string> command)
    {
        // shell tool: timeout -k 2 <seconds> sh -c <log line><command>
        if (command[0] == "timeout")
        {
            var script = Unlogged(command[^1]);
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

            if (script.Contains("head -c", StringComparison.Ordinal))
            {
                return _files.TryGetValue(path, out var bytes)
                    ? new ExecResult(0, Encoding.UTF8.GetString(bytes) + "\n" + bytes.Length + "\n", "")
                    : new ExecResult(1, "", $"head: cannot open '{path}' for reading: No such file or directory\n");
            }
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
