using Aspire.Hosting.ApplicationModel;
using k8s;
using k8s.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Autobots.AppHost;

/// <summary>
/// Watches the cluster for pods with the label <c>autobots.sandbox=true</c> and shows each one in the Aspire
/// dashboard as a child of <c>sandboxes</c>, with its state, labels and pod log. It runs only when Kubernetes
/// computers are on (<c>Sandbox:Kubernetes:Enabled</c>).
/// </summary>
public sealed class KubernetesSandboxWatcher(
    SandboxesResource parent,
    ResourceNotificationService notifications,
    ResourceLoggerService loggers,
    IConfiguration configuration,
    ILogger<KubernetesSandboxWatcher> logger) : BackgroundService
{
    private readonly Dictionary<string, SandboxResource> _known = [];
    private readonly Dictionary<string, CancellationTokenSource> _logStreams = [];
    private readonly string _namespace = configuration["Sandbox:Kubernetes:Namespace"] ?? "default";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!string.Equals(configuration["Sandbox:Kubernetes:Enabled"], "true", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            using var client = new Kubernetes(KubernetesClientConfiguration.BuildConfigFromConfigFile());
            while (!stoppingToken.IsCancellationRequested)
            {
                await WatchAsync(client, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is k8s.Autorest.HttpOperationException or HttpRequestException or IOException or k8s.Exceptions.KubeConfigException)
        {
            // No cluster, no Kubernetes sandboxes: the rest of the stack keeps running.
            logger.LogWarning(exception, "Kubernetes sandbox watcher stopped: the cluster is not reachable.");
        }
    }

    /// <summary>Lists the pods, then watches from that version. The cluster ends a watch after some minutes; the caller starts it again.</summary>
    private async Task WatchAsync(Kubernetes client, CancellationToken cancellationToken)
    {
        var selector = $"{SandboxExtensions.Label}=true";
        var list = await client.CoreV1.ListNamespacedPodAsync(_namespace, labelSelector: selector, cancellationToken: cancellationToken);
        foreach (var pod in list.Items)
        {
            await RefreshAsync(client, pod, cancellationToken);
        }

        await foreach (var (type, pod) in client.CoreV1.WatchListNamespacedPodAsync(
            _namespace, labelSelector: selector, resourceVersion: list.Metadata.ResourceVersion, cancellationToken: cancellationToken))
        {
            if (type == WatchEventType.Deleted)
            {
                await HideAsync(pod.Metadata.Name);
            }
            else
            {
                await RefreshAsync(client, pod, cancellationToken);
            }
        }
    }

    private async Task RefreshAsync(Kubernetes client, V1Pod pod, CancellationToken cancellationToken)
    {
        var name = pod.Metadata.Name;
        SandboxResource resource;
        lock (_known)
        {
            if (!_known.TryGetValue(name, out resource!))
            {
                resource = new SandboxResource(name, parent);
                _known[name] = resource;
            }
        }

        var running = pod.Status?.Phase == "Running";
        var state = running ? KnownResourceStates.Running
            : pod.Status?.Phase == "Pending" ? KnownResourceStates.Starting
            : KnownResourceStates.Exited;
        await notifications.PublishUpdateAsync(resource, snapshot => snapshot with
        {
            ResourceType = "Sandbox",
            IsHidden = false,
            State = new ResourceStateSnapshot(state, running ? KnownResourceStateStyles.Success : KnownResourceStateStyles.Info),
            StartTimeStamp = pod.Status?.StartTime,
            Relationships = [new RelationshipSnapshot(parent.Name, "Parent")],
            Properties =
            [
                new ResourcePropertySnapshot("pod.namespace", pod.Metadata.NamespaceProperty),
                new ResourcePropertySnapshot("pod.node", pod.Spec?.NodeName),
                new ResourcePropertySnapshot("container.image", pod.Spec?.Containers.FirstOrDefault()?.Image),
                // The labels of the provider: provider, bot, space, computer and scope.
                .. (pod.Metadata.Labels ?? new Dictionary<string, string>()).Where(l => l.Key.StartsWith("autobots.", StringComparison.Ordinal))
                    .Select(l => new ResourcePropertySnapshot(l.Key["autobots.".Length..], l.Value)),
            ],
        });

        if (running)
        {
            StartLogStream(client, name, resource, cancellationToken);
        }
    }

    private async Task HideAsync(string name)
    {
        SandboxResource? resource;
        lock (_known)
        {
            _known.Remove(name, out resource);
        }

        lock (_logStreams)
        {
            if (_logStreams.Remove(name, out var stream))
            {
                stream.Cancel();
            }
        }

        if (resource is not null)
        {
            await notifications.PublishUpdateAsync(resource, snapshot => snapshot with { IsHidden = true });
        }
    }

    private void StartLogStream(Kubernetes client, string name, SandboxResource resource, CancellationToken stoppingToken)
    {
        lock (_logStreams)
        {
            if (_logStreams.ContainsKey(name))
            {
                return;
            }

            var source = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            _logStreams[name] = source;
            _ = StreamLogsAsync(client, name, resource, source.Token);
        }
    }

    private async Task StreamLogsAsync(Kubernetes client, string name, SandboxResource resource, CancellationToken cancellationToken)
    {
        var log = loggers.GetLogger(resource);
        try
        {
            await using var stream = await client.CoreV1.ReadNamespacedPodLogAsync(name, _namespace, follow: true, cancellationToken: cancellationToken);
            using var reader = new StreamReader(stream);
            while (await reader.ReadLineAsync(cancellationToken) is { } line)
            {
                log.LogInformation("{Line}", line);
            }
        }
        catch (Exception exception) when (exception is k8s.Autorest.HttpOperationException or HttpRequestException or IOException or OperationCanceledException)
        {
            logger.LogDebug(exception, "Log stream for sandbox pod {Name} ended.", name);
        }
        finally
        {
            lock (_logStreams)
            {
                _logStreams.Remove(name);
            }
        }
    }
}
