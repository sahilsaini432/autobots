using Microsoft.Extensions.Logging;

namespace Autobots.Supervisor;

/// <summary>
/// A computer at its process or memory limit fails commands without naming the limit, so a failed
/// command gets one reading of the cgroup limits. One reading per computer per minute, as the
/// TypeScript supervisor does.
/// </summary>
public sealed class LimitWatcher(ComputerStore store, ILogger<LimitWatcher> logger)
{
    private const int ReadingIntervalSeconds = 60;
    private const double NearLimitShare = 0.9;

    // The reading command prints the cgroup v2 limits and counts of the container.
    private const string ReadScript =
        "for f in memory.max memory.current pids.max pids.current; do printf \"%s=\" $f; "
        + "cat /sys/fs/cgroup/$f 2>/dev/null || printf none; printf \" \"; done; echo; "
        + "grep -m1 \"^inactive_file\" /sys/fs/cgroup/memory.stat 2>/dev/null || true";

    private readonly Dictionary<string, DateTimeOffset> _lastReadingAt = new();

    /// <summary>Logs a warning when the computer is at 90 percent of a limit. Best effort: a failure is ignored.</summary>
    public async Task WarnNearLimitsAsync(string handle, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_lastReadingAt)
        {
            foreach (var (key, at) in _lastReadingAt)
            {
                if (now - at >= TimeSpan.FromSeconds(ReadingIntervalSeconds))
                {
                    _lastReadingAt.Remove(key);
                }
            }

            if (_lastReadingAt.TryGetValue(handle, out var last) && now - last < TimeSpan.FromSeconds(ReadingIntervalSeconds))
            {
                return;
            }

            _lastReadingAt[handle] = now;
        }

        try
        {
            var result = await ContainerExec.RunAsync(store.Docker, handle, ["sh", "-c", ReadScript], null, null, cancellationToken);
            if (result.ExitCode == 0)
            {
                Warn(handle, result.Stdout);
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or HttpRequestException or IOException)
        {
            logger.LogDebug(exception, "Could not read the limits of {Handle}.", handle);
        }
    }

    private void Warn(string handle, string output)
    {
        var lines = output.Split('\n');
        var values = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Split('=', 2))
            .Where(pair => pair.Length == 2)
            .ToDictionary(pair => pair[0], pair => pair[1], StringComparer.Ordinal);

        // The kernel frees idle file cache before it kills a process for memory, so it is not counted.
        var inactiveFile = lines.Length > 1 ? lines[1].Split(' ')[^1] : "0";
        if (NearLimit(values.GetValueOrDefault("memory.current"), values.GetValueOrDefault("memory.max"), inactiveFile, "memory", handle))
        {
            logger.LogWarning("The computer {Handle} is near its memory limit.", handle);
        }

        if (NearLimit(values.GetValueOrDefault("pids.current"), values.GetValueOrDefault("pids.max"), "0", "pids", handle))
        {
            logger.LogWarning("The computer {Handle} is near its process limit.", handle);
        }
    }

    private static bool NearLimit(string? currentText, string? maxText, string? subtractText, string kind, string handle)
    {
        if (!long.TryParse(currentText, out var current) || !long.TryParse(maxText, out var max) || max <= 0)
        {
            return false;
        }

        // cgroup values of "max" mean no limit. long.TryParse already refused them.
        if (long.TryParse(subtractText, out var subtract))
        {
            current = Math.Max(0, current - subtract);
        }

        return current >= max * NearLimitShare;
    }
}
