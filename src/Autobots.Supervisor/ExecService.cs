using System.Diagnostics;

namespace Autobots.Supervisor;

/// <summary>
/// Runs commands in computers. Each command makes a span, so the trace of the api call continues
/// into the computer. A command that times out leaves no trace behind: the marker file is removed.
/// </summary>
public sealed class ExecService(ComputerStore store, LimitWatcher limits)
{
    public async Task<ExecResponse> ExecAsync(string handle, ExecRequest request, CancellationToken cancellationToken)
    {
        using var activity = SupervisorTelemetry.Source.StartActivity("computer.exec");
        activity?.SetTag("computer.handle", handle);

        var argv = request.Command;
        string? marker = null;
        if (request.TimeoutMs is { } timeoutMs && timeoutMs > 0)
        {
            marker = $"/tmp/autobots-command-{Guid.NewGuid():N}.completed-124";
            argv = ExecTimeout.Wrap(argv, timeoutMs, marker);
        }

        var response = await ContainerExec.RunAsync(store.Docker, handle, argv, request.Environment, request.WorkingDirectory, cancellationToken);

        // The marker file only exists when the command ended with 124, so it is only read then.
        if (marker is not null && response.ExitCode == 124)
        {
            response = await SettleTimeoutMarkerAsync(handle, marker, response, cancellationToken);
        }

        if (response.ExitCode != 0)
        {
            await limits.WarnNearLimitsAsync(handle, cancellationToken);
        }

        return response;
    }

    /// <summary>
    /// When a command ends with 124, the marker file says whether the command itself chose 124 or
    /// the timeout stopped it. Either way the marker goes away. Returns the response to send back.
    /// </summary>
    private async Task<ExecResponse> SettleTimeoutMarkerAsync(string handle, string marker, ExecResponse response, CancellationToken cancellationToken)
    {
        try
        {
            var check = await ContainerExec.RunAsync(store.Docker, handle, ["test", "-e", marker], null, null, cancellationToken);
            if (check.ExitCode != 0)
            {
                // The timeout stopped the command. Say so in the output, as the TypeScript supervisor does.
                response = response with { Stderr = $"{response.Stderr}[the command stopped after its time limit]\n" };
            }

            await ContainerExec.RunAsync(store.Docker, handle, ["rm", "-f", marker], null, null, cancellationToken);
        }
        catch (Exception exception) when (exception is OperationCanceledException or HttpRequestException or IOException)
        {
            // The marker is a best-effort detail. A failure here does not change the command result.
        }

        return response;
    }
}
