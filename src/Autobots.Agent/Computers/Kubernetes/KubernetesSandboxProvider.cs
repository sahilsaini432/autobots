using System.Net;
using System.Text;
using k8s;
using k8s.Autorest;
using k8s.Models;

namespace Autobots.Agent.Computers.Kubernetes;

/// <summary>The settings of the Kubernetes provider. The host sets them in the <c>Sandbox:Kubernetes</c> configuration section.</summary>
public sealed class KubernetesSandboxOptions
{
    /// <summary>Turns the provider on. It is also on when <c>Sandbox:Provider</c> is <c>kubernetes</c>.</summary>
    public bool Enabled { get; set; }

    /// <summary>The namespace of the computer pods and their volume claims.</summary>
    /// <summary>The namespace of the computers. Empty means the namespace of the pod in a cluster, else <c>default</c>.</summary>
    public string Namespace { get; set; } = "";

    /// <summary>The image of a computer. The cluster must be able to pull it, or have it already.</summary>
    public string Image { get; set; } = "debian:bookworm-slim";

    /// <summary>The size of the workspace volume claim.</summary>
    public string StorageSize { get; set; } = "5Gi";

    /// <summary>The storage class of the workspace volume claim. Empty uses the default class of the cluster.</summary>
    public string? StorageClass { get; set; }

    /// <summary>Where the workspace volume is mounted. It is the home of the computer image, as on Docker.</summary>
    public string WorkspacePath { get; set; } = "/home/autobots";

    /// <summary>The memory limit of a computer.</summary>
    public string Memory { get; set; } = "1Gi";

    /// <summary>The CPU limit of a computer.</summary>
    public string Cpu { get; set; } = "1";

    /// <summary>How long a new pod can take to start.</summary>
    public TimeSpan StartTimeout { get; set; } = TimeSpan.FromMinutes(3);

    /// <summary>The OTLP settings that the computers get, as on Docker. Empty means no telemetry.</summary>
    public string? OtlpEndpoint { get; set; }

    public string? OtlpProtocol { get; set; }

    public string? OtlpHeaders { get; set; }
}

/// <summary>
/// Runs each computer as a pod in a Kubernetes cluster. The workspace is a persistent volume claim, so
/// it stays when the pod goes away. A pod cannot stop and start again, so a stop deletes the pod and the
/// next call makes it again on the same claim.
/// </summary>
public sealed class KubernetesSandboxProvider(IKubernetes client, KubernetesSandboxOptions options) : ISandboxProvider
{
    public const string ProviderId = "kubernetes";

    /// <summary>The port of the screen gateway in the computer image.</summary>
    public const int ScreenPort = 6080;

    private const string Container = "computer";

    public string Id => ProviderId;

    public static string ClaimName(string name) => $"{name}-workspace";

    public async Task<string> EnsureRunningAsync(SandboxSpec spec, CancellationToken cancellationToken)
    {
        await EnsureClaimAsync(spec, cancellationToken);
        var pod = await ReadPodAsync(spec.Name, cancellationToken);
        if (pod?.Status?.Phase is "Succeeded" or "Failed")
        {
            await DeleteAsync(spec.Name, cancellationToken);
            await WaitAsync(spec.Name, p => p is null, cancellationToken);
            pod = null;
        }

        if (pod is null)
        {
            try
            {
                await client.CoreV1.CreateNamespacedPodAsync(PodOf(spec), options.Namespace, cancellationToken: cancellationToken);
            }
            catch (HttpOperationException e) when (e.Response.StatusCode == HttpStatusCode.Conflict)
            {
                // Another process made the same pod first. Use it.
            }
        }

        if (pod?.Status?.Phase != "Running")
        {
            await WaitAsync(spec.Name, p => p?.Status?.Phase == "Running", cancellationToken);
        }

        return spec.Name;
    }

    public async Task<ExecResult> ExecAsync(string handle, IReadOnlyList<string> command, IReadOnlyDictionary<string, string>? environment, CancellationToken cancellationToken)
    {
        // An exec of the cluster API takes no environment, so env sets it for the program.
        List<string> argv = [];
        if (environment is { Count: > 0 })
        {
            argv.Add("env");
            argv.AddRange(environment.Select(e => $"{e.Key}={e.Value}"));
        }

        argv.AddRange(command);
        string output = "", error = "";
        var exitCode = await client.NamespacedPodExecAsync(handle, options.Namespace, Container, argv, false, async (stdin, stdout, stderr) =>
        {
            stdin.Dispose();
            using var outReader = new StreamReader(stdout, Encoding.UTF8);
            using var errReader = new StreamReader(stderr, Encoding.UTF8);
            var outText = outReader.ReadToEndAsync(cancellationToken);
            var errText = errReader.ReadToEndAsync(cancellationToken);
            output = await outText;
            error = await errText;
        }, cancellationToken);
        return new ExecResult(exitCode, output, error);
    }

    public Task StopAsync(string handle, CancellationToken cancellationToken) => DeleteAsync(handle, cancellationToken);

    public async Task DeleteAsync(string handle, CancellationToken cancellationToken)
    {
        try
        {
            await client.CoreV1.DeleteNamespacedPodAsync(handle, options.Namespace, gracePeriodSeconds: 5, cancellationToken: cancellationToken);
        }
        catch (HttpOperationException e) when (e.Response.StatusCode == HttpStatusCode.NotFound)
        {
        }
    }

    private async Task EnsureClaimAsync(SandboxSpec spec, CancellationToken cancellationToken)
    {
        var claim = new V1PersistentVolumeClaim
        {
            Metadata = new V1ObjectMeta { Name = ClaimName(spec.Name), Labels = LabelsOf(spec) },
            Spec = new V1PersistentVolumeClaimSpec
            {
                AccessModes = ["ReadWriteOnce"],
                StorageClassName = string.IsNullOrWhiteSpace(options.StorageClass) ? null : options.StorageClass,
                Resources = new V1VolumeResourceRequirements { Requests = new Dictionary<string, ResourceQuantity> { ["storage"] = new(options.StorageSize) } },
            },
        };
        try
        {
            await client.CoreV1.CreateNamespacedPersistentVolumeClaimAsync(claim, options.Namespace, cancellationToken: cancellationToken);
        }
        catch (HttpOperationException e) when (e.Response.StatusCode == HttpStatusCode.Conflict)
        {
            // The claim already exists: the workspace of an earlier pod.
        }
    }

    private async Task<V1Pod?> ReadPodAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            return await client.CoreV1.ReadNamespacedPodAsync(name, options.Namespace, cancellationToken: cancellationToken);
        }
        catch (HttpOperationException e) when (e.Response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    /// <summary>Watches one pod until the condition holds. The watch starts after a read, so no change between the two is lost.</summary>
    private async Task WaitAsync(string name, Func<V1Pod?, bool> done, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.StartTimeout);
        try
        {
            while (true)
            {
                var list = await client.CoreV1.ListNamespacedPodAsync(options.Namespace, fieldSelector: $"metadata.name={name}", cancellationToken: timeout.Token);
                var pod = list.Items.FirstOrDefault();
                if (done(pod))
                {
                    return;
                }

                ThrowIfBroken(pod);
                var events = client.CoreV1.WatchListNamespacedPodAsync(
                    options.Namespace, fieldSelector: $"metadata.name={name}", resourceVersion: list.Metadata.ResourceVersion, cancellationToken: timeout.Token);
                await foreach (var (type, changed) in events)
                {
                    var current = type == WatchEventType.Deleted ? null : changed;
                    if (done(current))
                    {
                        return;
                    }

                    ThrowIfBroken(current);
                }

                // The cluster ended the watch. Read again and watch again.
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"The computer pod {name} did not start in {options.StartTimeout.TotalSeconds:0} seconds.");
        }
    }

    /// <summary>A pod that cannot pull its image or start its container never runs. Say why at once.</summary>
    private static void ThrowIfBroken(V1Pod? pod)
    {
        var waiting = pod?.Status?.ContainerStatuses?.FirstOrDefault()?.State?.Waiting;
        if (waiting?.Reason is "ErrImagePull" or "ImagePullBackOff" or "InvalidImageName" or "CreateContainerConfigError" or "CrashLoopBackOff")
        {
            throw new InvalidOperationException($"The computer pod cannot start: {waiting.Reason}. {waiting.Message}".Trim());
        }
    }

    private static Dictionary<string, string> LabelsOf(SandboxSpec spec)
    {
        var labels = new Dictionary<string, string>
        {
            ["autobots.sandbox"] = "true",
            ["autobots.provider"] = ProviderId,
            ["autobots.space-id"] = spec.SpaceId.ToString("D"),
            ["autobots.computer-id"] = spec.ComputerId.ToString("D"),
            ["autobots.scope"] = spec.Scope,
        };
        if (spec.BotId is { } botId)
        {
            labels["autobots.bot-id"] = botId.ToString("D");
        }

        return labels;
    }

    private static V1EnvVar Env(string name, string value) => new() { Name = name, Value = value };

    private V1Pod PodOf(SandboxSpec spec)
    {
        // The telemetry settings go into the computer, as on Docker. The service name is the pod name.
        List<V1EnvVar> env = [Env("OTEL_SERVICE_NAME", spec.Name)];
        if (!string.IsNullOrWhiteSpace(options.OtlpEndpoint))
        {
            env.Add(Env("OTEL_EXPORTER_OTLP_ENDPOINT", options.OtlpEndpoint));
            if (!string.IsNullOrWhiteSpace(options.OtlpProtocol))
            {
                env.Add(Env("OTEL_EXPORTER_OTLP_PROTOCOL", options.OtlpProtocol));
            }

            if (!string.IsNullOrWhiteSpace(options.OtlpHeaders))
            {
                env.Add(Env("OTEL_EXPORTER_OTLP_HEADERS", options.OtlpHeaders));
            }
        }

        var limits = new Dictionary<string, ResourceQuantity> { ["memory"] = new(options.Memory), ["cpu"] = new(options.Cpu) };
        return new V1Pod
        {
            Metadata = new V1ObjectMeta { Name = spec.Name, Labels = LabelsOf(spec) },
            Spec = new V1PodSpec
            {
                RestartPolicy = "Always",
                AutomountServiceAccountToken = false,
                // A new claim is owned by root. The group of the computer user (gid 1000) gets write access to it,
                // as a Docker volume takes the owner of the home folder of the image.
                SecurityContext = new V1PodSecurityContext { FsGroup = 1000 },
                Containers =
                [
                    new V1Container
                    {
                        Name = Container,
                        Image = options.Image,
                        ImagePullPolicy = "IfNotPresent",
                        // The same start as on Docker: the image startup script makes the identity files, then the pod sleeps.
                        Command =
                        [
                            "/usr/bin/env", "-u", "LD_PRELOAD",
                            "/bin/bash", "-c",
                            "[ -f /usr/local/lib/autobots-user-env.sh ] && . /usr/local/lib/autobots-user-env.sh; exec sleep infinity",
                        ],
                        WorkingDir = options.WorkspacePath,
                        Env = env,
                        Ports = [new V1ContainerPort { ContainerPort = ScreenPort, Name = "screen" }],
                        Resources = new V1ResourceRequirements { Limits = limits },
                        VolumeMounts = [new V1VolumeMount { MountPath = options.WorkspacePath, Name = "workspace" }],
                    },
                ],
                Volumes = [new V1Volume { Name = "workspace", PersistentVolumeClaim = new V1PersistentVolumeClaimVolumeSource { ClaimName = ClaimName(spec.Name) } }],
            },
        };
    }
}
