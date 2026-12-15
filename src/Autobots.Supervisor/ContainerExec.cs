using Docker.DotNet;
using Docker.DotNet.Models;

namespace Autobots.Supervisor;

/// <summary>Runs one command in a container with Docker exec and reads its whole output.</summary>
internal static class ContainerExec
{
    public static async Task<ExecResponse> RunAsync(
        DockerClient docker,
        string handle,
        IReadOnlyList<string> argv,
        IReadOnlyDictionary<string, string>? environment,
        string? workingDirectory,
        CancellationToken cancellationToken)
    {
        var created = await docker.Exec.ExecCreateContainerAsync(handle, new ContainerExecCreateParameters
        {
            AttachStdout = true,
            AttachStderr = true,
            Tty = false,
            WorkingDir = workingDirectory,
            Cmd = [.. argv],
            Env = environment?.Select(p => $"{p.Key}={p.Value}").ToList(),
        }, cancellationToken);

        using var stream = await docker.Exec.StartAndAttachContainerExecAsync(created.ID, false, cancellationToken);
        var (stdout, stderr) = await stream.ReadOutputToEndAsync(cancellationToken);
        var inspect = await docker.Exec.InspectContainerExecAsync(created.ID, cancellationToken);
        return new ExecResponse((int)inspect.ExitCode, stdout, stderr);
    }
}
