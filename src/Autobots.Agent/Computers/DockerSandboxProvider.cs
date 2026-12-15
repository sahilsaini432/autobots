using System.Net;
using System.Text;
using Docker.DotNet;
using Docker.DotNet.Models;

namespace Autobots.Agent.Computers;

/// <summary>Settings of the Docker computer. The host sets them in the <c>Sandbox</c> configuration section.</summary>
public sealed class DockerSandboxOptions
{
    /// <summary>The image of a computer. It needs <c>sh</c>, <c>find</c>, <c>head</c>, <c>timeout</c> and <c>sleep</c>.</summary>
    public string Image { get; set; } = "debian:bookworm-slim";

    public long MemoryBytes { get; set; } = 1L << 30;

    public long NanoCpus { get; set; } = 1_000_000_000;

    public long PidsLimit { get; set; } = 512;

    /// <summary>Where the workspace volume is mounted. Commands start here.</summary>
    public string WorkspacePath { get; set; } = "/workspace";

    /// <summary>
    /// The OTLP endpoint that the computer sends its telemetry to, as the computer sees it. Empty means no telemetry.
    /// The AppHost sets it as <c>SANDBOX_OTLP_ENDPOINT</c>.
    /// </summary>
    public string? OtlpEndpoint { get; set; }

    /// <summary><c>grpc</c> or <c>http/protobuf</c>. Empty keeps the default of the exporter.</summary>
    public string? OtlpProtocol { get; set; }

    /// <summary>The headers for the OTLP endpoint, as <c>name=value,name=value</c>.</summary>
    public string? OtlpHeaders { get; set; }
}

/// <summary>A computer that is a Docker container with a named volume for the workspace.</summary>
public sealed class DockerSandboxProvider(DockerSandboxOptions options) : ISandboxProvider, IDisposable
{
    public const string ProviderId = "docker";
    public const string SandboxLabel = "autobots.sandbox";

    private readonly Lazy<DockerClient> _docker = new(() => new DockerClientConfiguration().CreateClient());

    public string Id => ProviderId;

    public async Task<string> EnsureRunningAsync(SandboxSpec spec, CancellationToken cancellationToken)
    {
        var docker = _docker.Value;
        ContainerInspectResponse? container = await FindAsync(docker, spec.Name, cancellationToken);
        if (container is null)
        {
            await EnsureImageAsync(docker, cancellationToken);
            try
            {
                await docker.Containers.CreateContainerAsync(CreateParameters(spec), cancellationToken);
            }
            catch (DockerApiException e) when (e.StatusCode == HttpStatusCode.Conflict)
            {
                // Another process made the same computer first. Use it.
            }

            container = await FindAsync(docker, spec.Name, cancellationToken)
                ?? throw new InvalidOperationException($"The computer {spec.Name} was not found after it was made.");
        }

        if (!container.State.Running)
        {
            try
            {
                await docker.Containers.StartContainerAsync(container.ID, new ContainerStartParameters(), cancellationToken);
            }
            catch (DockerApiException e) when (e.StatusCode == HttpStatusCode.NotModified)
            {
            }
        }

        return spec.Name;
    }

    public async Task<ExecResult> ExecAsync(string handle, IReadOnlyList<string> command, IReadOnlyDictionary<string, string>? environment, CancellationToken cancellationToken)
    {
        var docker = _docker.Value;
        var created = await docker.Exec.ExecCreateContainerAsync(handle, new ContainerExecCreateParameters
        {
            AttachStdout = true,
            AttachStderr = true,
            Tty = false,
            WorkingDir = options.WorkspacePath,
            Cmd = [.. command],
            Env = environment?.Select(p => $"{p.Key}={p.Value}").ToList(),
        }, cancellationToken);

        using var stream = await docker.Exec.StartAndAttachContainerExecAsync(created.ID, false, cancellationToken);
        var (stdout, stderr) = await stream.ReadOutputToEndAsync(cancellationToken);
        var inspect = await docker.Exec.InspectContainerExecAsync(created.ID, cancellationToken);
        return new ExecResult((int)inspect.ExitCode, stdout, stderr);
    }

    public async Task StopAsync(string handle, CancellationToken cancellationToken)
    {
        try
        {
            await _docker.Value.Containers.StopContainerAsync(handle, new ContainerStopParameters { WaitBeforeKillSeconds = 5 }, cancellationToken);
        }
        catch (DockerContainerNotFoundException)
        {
        }
        catch (DockerApiException e) when (e.StatusCode == HttpStatusCode.NotModified)
        {
        }
    }

    public async Task DeleteAsync(string handle, CancellationToken cancellationToken)
    {
        try
        {
            await _docker.Value.Containers.RemoveContainerAsync(handle, new ContainerRemoveParameters { Force = true }, cancellationToken);
        }
        catch (DockerContainerNotFoundException)
        {
        }
    }

    public void Dispose()
    {
        if (_docker.IsValueCreated)
        {
            _docker.Value.Dispose();
        }
    }

    private CreateContainerParameters CreateParameters(SandboxSpec spec)
    {
        var labels = new Dictionary<string, string>
        {
            [SandboxLabel] = "true",
            ["autobots.provider"] = ProviderId,
            ["autobots.space-id"] = spec.SpaceId.ToString("D"),
            ["autobots.computer-id"] = spec.ComputerId.ToString("D"),
            ["autobots.scope"] = spec.Scope,
        };
        if (spec.BotId is { } botId)
        {
            labels["autobots.bot-id"] = botId.ToString("D");
        }

        var env = new List<string> { $"OTEL_SERVICE_NAME={spec.Name}" };
        var hostConfig = new HostConfig
        {
            Binds = [$"autobots-ws-{spec.ComputerId:N}:{options.WorkspacePath}"],
            Memory = options.MemoryBytes,
            NanoCPUs = options.NanoCpus,
            PidsLimit = options.PidsLimit,
            Init = true,
            // Lets a computer reach the host on Linux too. Docker Desktop has the name already.
            ExtraHosts = ["host.docker.internal:host-gateway"],
        };
        if (!string.IsNullOrWhiteSpace(options.OtlpEndpoint))
        {
            env.Add($"OTEL_EXPORTER_OTLP_ENDPOINT={options.OtlpEndpoint}");
            if (!string.IsNullOrWhiteSpace(options.OtlpProtocol))
            {
                env.Add($"OTEL_EXPORTER_OTLP_PROTOCOL={options.OtlpProtocol}");
            }

            if (!string.IsNullOrWhiteSpace(options.OtlpHeaders))
            {
                env.Add($"OTEL_EXPORTER_OTLP_HEADERS={options.OtlpHeaders}");
            }
        }

        return new CreateContainerParameters
        {
            Name = spec.Name,
            Image = options.Image,
            Cmd = ["sleep", "infinity"],
            WorkingDir = options.WorkspacePath,
            Labels = labels,
            Env = env,
            HostConfig = hostConfig,
        };
    }

    private static async Task<ContainerInspectResponse?> FindAsync(DockerClient docker, string name, CancellationToken cancellationToken)
    {
        try
        {
            return await docker.Containers.InspectContainerAsync(name, cancellationToken);
        }
        catch (DockerContainerNotFoundException)
        {
            return null;
        }
    }

    private async Task EnsureImageAsync(DockerClient docker, CancellationToken cancellationToken)
    {
        try
        {
            await docker.Images.InspectImageAsync(options.Image, cancellationToken);
            return;
        }
        catch (DockerImageNotFoundException)
        {
        }

        var separator = options.Image.LastIndexOf(':');
        var hasTag = separator > options.Image.LastIndexOf('/');
        await docker.Images.CreateImageAsync(
            new ImagesCreateParameters
            {
                FromImage = hasTag ? options.Image[..separator] : options.Image,
                Tag = hasTag ? options.Image[(separator + 1)..] : "latest",
            },
            null,
            new Progress<JSONMessage>(),
            cancellationToken);
    }
}
