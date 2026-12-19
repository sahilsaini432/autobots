using Autobots.Supervisor;

namespace Autobots.Supervisor.Tests;

public class ExecTimeoutTests
{
    private static readonly string[] Command = ["echo", "hi"];

    private static readonly string[] Wrapped =
    [
        "timeout",
        "--kill-after=1s",
        "5s",
        "sh",
        "-c",
        "\"$@\"; status=$?; if [ \"$status\" -eq 124 ]; then : > \"$0\"; fi; exit \"$status\"",
        "/tmp/marker",
        "echo",
        "hi",
    ];

    [Fact]
    public void Wrap_puts_the_command_behind_the_timeout_and_the_marker()
    {
        Assert.Equal(Wrapped, ExecTimeout.Wrap(Command, 5000, "/tmp/marker"));
    }

    [Theory]
    [InlineData(1500, 1)]
    [InlineData(999, 0)]
    [InlineData(60000, 60)]
    public void Wrap_rounds_the_time_down_to_whole_seconds(int timeoutMs, int seconds)
    {
        var wrapped = ExecTimeout.Wrap(True, timeoutMs, "/tmp/marker");
        Assert.Equal($"{seconds}s", wrapped[2]);
    }

    private static readonly string[] True = ["true"];

    [Theory]
    [InlineData(124, false, true)]   // the timeout stopped the command
    [InlineData(124, true, false)]   // the command itself chose 124
    [InlineData(0, false, false)]
    [InlineData(1, false, false)]
    [InlineData(137, false, false)]  // killed by a signal, not the timeout wrapper
    public void TimedOut_needs_exit_124_and_no_completion_marker(int exitCode, bool completed, bool expected)
    {
        Assert.Equal(expected, ExecTimeout.TimedOut(exitCode, completed));
    }
}
