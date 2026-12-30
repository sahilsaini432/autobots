using System.Net;
using Docker.DotNet;
using Docker.DotNet.Models;

namespace Autobots.Supervisor;

/// <summary>
/// The lifecycle of the computer containers: make, start, stop, delete and inspect.
/// The supervisor owns the Docker socket, as the TypeScript supervisor does.
/// </summary>
public sealed class ComputerStore(SupervisorOptions options) : IDisposable
{
    public const string SandboxLabel = "autobots.sandbox";

    private readonly Lazy<DockerClient> _docker = new(() => new DockerClientConfiguration().CreateClient());

    public ComputerStore(SupervisorOptions options, DockerClient docker) : this(options)
    {
        _docker = new(() => docker);
    }

    /// <summary>The Docker client. Other services of the supervisor use it too.</summary>
    public DockerClient Docker => _docker.Value;

    private readonly Lock _pullGate = new();
    private readonly KeyedLock _computerLock = new();
    private readonly Dictionary<string, Task> _pulls = [];

    /// <summary>
    /// Pulls the computer image when Docker does not have it. A caller that stops waiting does not stop the pull.
    /// </summary>
    public async Task EnsureImageAsync(string image, CancellationToken cancellationToken)
    {
        try
        {
            await Docker.Images.InspectImageAsync(image, cancellationToken);
            return;
        }
        catch (DockerImageNotFoundException)
        {
        }

        await StartPull(image, CancellationToken.None).WaitAsync(cancellationToken);
        await Docker.Images.InspectImageAsync(image, cancellationToken);
    }

    /// <summary>Refreshes the configured images without blocking startup or users of the cached images.</summary>
    public Task RefreshImagesAsync(ILogger logger, CancellationToken cancellationToken) =>
        Task.WhenAll(options.Images.Select(image => RefreshImageAsync(image, logger, cancellationToken)));

    private async Task RefreshImageAsync(string image, ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            await StartPull(image, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not refresh the computer image {Image}; the cached image will be used.", image);
        }
    }

    private Task StartPull(string image, CancellationToken cancellationToken)
    {
        lock (_pullGate)
        {
            if (!_pulls.TryGetValue(image, out var pull) || pull.IsCompleted)
            {
                pull = PullImageAsync(image, cancellationToken);
                _pulls[image] = pull;
            }

            return pull;
        }
    }

    private async Task PullImageAsync(string image, CancellationToken cancellationToken)
    {
        // Without a tag, Docker pulls every tag of the repository.
        var colon = image.LastIndexOf(':');
        var tagged = !image.Contains('@') && colon > image.LastIndexOf('/');
        var parameters = new ImagesCreateParameters
        {
            FromImage = tagged ? image[..colon] : image,
            Tag = tagged ? image[(colon + 1)..] : image.Contains('@') ? null : "latest",
        };
        var progress = new PullProgress();
        await Docker.Images.CreateImageAsync(parameters, null, progress, cancellationToken);
        if (progress.Error is { } error)
        {
            throw new InvalidOperationException($"The computer image pull failed: {error}");
        }
    }

    private sealed class PullProgress : IProgress<JSONMessage>
    {
        public string? Error { get; private set; }

        public void Report(JSONMessage value) => Error ??= value.ErrorMessage ?? value.Error?.Message;
    }

    /// <summary>
    /// Makes the computer if it does not exist and starts it when it is stopped. Returns the state
    /// after the call: <c>running</c>, or <c>missing</c> when the container could not be made.
    /// Safe to call again.
    /// </summary>
    public Task<string> EnsureRunningAsync(ComputerCreateRequest spec, CancellationToken cancellationToken) =>
        _computerLock.RunAsync(spec.Name, () => EnsureRunningCoreAsync(spec, cancellationToken));

    private async Task<string> EnsureRunningCoreAsync(ComputerCreateRequest spec, CancellationToken cancellationToken)
    {
        var docker = _docker.Value;
        var wanted = options.ResolveImage(spec.Image);
        ContainerInspectResponse? container = await InspectAsync(spec.Name, cancellationToken);
        if (container is { State.Running: false }
            && container.Config.Labels is { } labels
            && labels.TryGetValue(SandboxLabel, out var sandbox) && sandbox == "true"
            && labels.TryGetValue("autobots.computer-id", out var id) && id == spec.ComputerId.ToString("D"))
        {
            try
            {
                var image = await docker.Images.InspectImageAsync(wanted, cancellationToken);
                if (container.Image != image.ID)
                {
                    await docker.Containers.RemoveContainerAsync(container.ID, new ContainerRemoveParameters(), cancellationToken);
                    container = null;
                }
            }
            catch (DockerImageNotFoundException)
            {
                // The old container can still start when its configured image tag is unavailable.
            }
            catch (DockerContainerNotFoundException)
            {
                container = await InspectAsync(spec.Name, cancellationToken);
            }
            catch (DockerApiException e) when (e.StatusCode == HttpStatusCode.Conflict)
            {
                // Another supervisor started the container before Docker could remove it.
                container = await InspectAsync(spec.Name, cancellationToken);
            }
        }

        if (container is null)
        {
            await EnsureImageAsync(wanted, cancellationToken);
            try
            {
                await docker.Containers.CreateContainerAsync(CreateParameters(spec, wanted), cancellationToken);
            }
            catch (DockerApiException e) when (e.StatusCode == HttpStatusCode.Conflict)
            {
                // Another process made the same computer first. Use it.
            }

            container = await InspectAsync(spec.Name, cancellationToken)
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

        return "running";
    }

    /// <summary>Inspects the state of a container: <c>running</c>, <c>stopped</c> or <c>missing</c>.</summary>
    public async Task<string> StateAsync(string name, CancellationToken cancellationToken)
    {
        var container = await InspectAsync(name, cancellationToken);
        if (container is null)
        {
            return "missing";
        }

        return container.State.Running ? "running" : "stopped";
    }

    /// <summary>
    /// The address of the screen gateway of a computer: the port Docker published for it on the
    /// host loopback. The web app reaches the screen through this address.
    /// </summary>
    public async Task<string> ScreenEndpointAsync(string name, CancellationToken cancellationToken)
    {
        var container = await InspectAsync(name, cancellationToken)
            ?? throw new KeyNotFoundException($"The computer {name} was not found.");
        if (options.Network is not null)
        {
            return $"http://{name}:{ScreenScripts.GatewayPort}";
        }

        // The assigned host port is in the network settings; the host config keeps the request,
        // which has an empty port.
        if (container.NetworkSettings?.Ports is { } ports
            && ports.TryGetValue($"{ScreenScripts.GatewayPort}/tcp", out var published)
            && published.Count > 0
            && published[0].HostPort is { Length: > 0 } hostPort)
        {
            return $"http://127.0.0.1:{hostPort}";
        }

        throw new InvalidOperationException(
            "The computer does not publish the screen port. Delete the computer and ask for it again.");
    }

    /// <summary>The labels of a container, or an empty set when it does not exist.</summary>
    public async Task<IReadOnlyDictionary<string, string>> LabelsAsync(string name, CancellationToken cancellationToken)
    {
        var container = await InspectAsync(name, cancellationToken);
        return container?.Config.Labels is { } labels
            ? new Dictionary<string, string>(labels)
            : new Dictionary<string, string>();
    }

    public Task StopAsync(string name, CancellationToken cancellationToken) =>
        _computerLock.RunAsync(name, () => StopCoreAsync(name, cancellationToken));

    private async Task StopCoreAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            await _docker.Value.Containers.StopContainerAsync(name, new ContainerStopParameters { WaitBeforeKillSeconds = 5 }, cancellationToken);
        }
        catch (DockerContainerNotFoundException)
        {
        }
        catch (DockerApiException e) when (e.StatusCode == HttpStatusCode.NotModified)
        {
        }
    }

    public Task DeleteAsync(string name, CancellationToken cancellationToken) =>
        _computerLock.RunAsync(name, () => DeleteCoreAsync(name, cancellationToken));

    private async Task DeleteCoreAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            await _docker.Value.Containers.RemoveContainerAsync(name, new ContainerRemoveParameters { Force = true }, cancellationToken);
        }
        catch (DockerContainerNotFoundException)
        {
        }
    }

    private static async Task<ContainerInspectResponse?> InspectAsync(DockerClient docker, string name, CancellationToken cancellationToken)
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

    private Task<ContainerInspectResponse?> InspectAsync(string name, CancellationToken cancellationToken) =>
        InspectAsync(_docker.Value, name, cancellationToken);

    public static string VolumeName(Guid computerId) => $"autobots-ws-{computerId:N}";

    private CreateContainerParameters CreateParameters(ComputerCreateRequest spec, string image)
    {
        var labels = new Dictionary<string, string>
        {
            [SandboxLabel] = "true",
            ["autobots.provider"] = "docker",
            ["autobots.space-id"] = spec.SpaceId.ToString("D"),
            ["autobots.computer-id"] = spec.ComputerId.ToString("D"),
            ["autobots.scope"] = spec.Scope,
        };
        if (spec.BotId is { } botId)
        {
            labels["autobots.bot-id"] = botId.ToString("D");
        }

        // The telemetry settings of the AppHost go into the container, so its programs can send
        // logs, traces and metrics to the dashboard. The service name is the container name, so
        // the dashboard shows the telemetry on the resource of the container.
        var env = new List<string> { $"OTEL_SERVICE_NAME={spec.Name}" };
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

        var hostConfig = new HostConfig
        {
            Binds = [$"{VolumeName(spec.ComputerId)}:{options.WorkspacePath}"],
            Memory = options.MemoryBytes,
            NanoCPUs = (long)(options.Cpus * 1_000_000_000),
            PidsLimit = options.PidsLimit,
            Init = true,
            // Lets a computer reach the host on Linux too. Docker Desktop has the name already.
            ExtraHosts = ["host.docker.internal:host-gateway"],
            // The screen gateway listens on this port in the container. Docker publishes it on the
            // host loopback with a free port, so only processes of this machine can reach it.
            // On a shared network the other services reach the gateway by the computer name, so no port is published.
            NetworkMode = options.Network,
            PortBindings = options.Network is not null ? null : new Dictionary<string, IList<PortBinding>>
            {
                [$"{ScreenScripts.GatewayPort}/tcp"] = [new PortBinding { HostIP = "127.0.0.1", HostPort = "" }],
            },
        };

        return new CreateContainerParameters
        {
            Name = spec.Name,
            Image = image,
            // The computer image turns on the nss_wrapper identity lookup through its own
            // environment, but it makes the lookup files in its startup script, which this does not
            // run. Without the files every later command prints lookup errors to its standard
            // error. The startup script of the image makes the files first. The wrapper is dropped
            // while the files are made, as the image startup does, so that work stays quiet. An
            // image without the script simply sleeps.
            Cmd =
            [
                "/usr/bin/env", "-u", "LD_PRELOAD",
                "/bin/bash", "-c",
                "[ -f /usr/local/lib/autobots-user-env.sh ] && . /usr/local/lib/autobots-user-env.sh; exec sleep infinity",
            ],
            WorkingDir = options.WorkspacePath,
            Labels = labels,
            Env = env,
            HostConfig = hostConfig,
        };
    }

    public void Dispose()
    {
        _computerLock.Dispose();
        if (_docker.IsValueCreated)
        {
            _docker.Value.Dispose();
        }
    }
}
