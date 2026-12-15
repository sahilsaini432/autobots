namespace Autobots.Supervisor;

/// <summary>
/// The timeout wrapper of a command, as the TypeScript supervisor uses it. GNU <c>timeout</c>
/// exits with 124 when it stops a command, but a command can also exit with 124 on its own.
/// The wrapper writes a marker file when the command ends with 124 by itself, so the supervisor
/// can tell the two apart.
/// </summary>
public static class ExecTimeout
{
    /// <summary>Wraps a command so <c>timeout</c> stops it after <paramref name="timeoutMs"/>.</summary>
    /// <param name="argv">The command to run.</param>
    /// <param name="timeoutMs">The time limit. The wrapper rounds it down to whole seconds.</param>
    /// <param name="completionMarker">A file path inside the computer. The wrapper makes it when the command ends with 124 by itself.</param>
    public static IReadOnlyList<string> Wrap(IReadOnlyList<string> argv, int timeoutMs, string completionMarker) =>
    [
        "timeout",
        "--kill-after=1s",
        $"{timeoutMs / 1000}s",
        "sh",
        "-c",
        "\"$@\"; status=$?; if [ \"$status\" -eq 124 ]; then : > \"$0\"; fi; exit \"$status\"",
        completionMarker,
        .. argv,
    ];

    /// <summary>
    /// True when the exit code means the timeout stopped the command, and not the command
    /// itself ended with 124.
    /// </summary>
    public static bool TimedOut(int exitCode, bool completedWithExit124) => exitCode == 124 && !completedWithExit124;
}
