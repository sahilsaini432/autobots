using System.Diagnostics.Metrics;
using Docker.DotNet;
using Docker.DotNet.Models;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;

namespace Autobots.AppHost;

/// <summary>
/// Reads the CPU and memory of one sandbox container from Docker and sends them to the dashboard as OTLP metrics.
/// The service name is the container name, so the dashboard shows the metrics on the resource of the container.
/// A plain container has no program that sends such metrics, so the AppHost does it for the container.
/// </summary>
internal sealed class SandboxMetrics : IDisposable
{
    private readonly Meter _meter;
    private readonly MeterProvider _provider;
    private double _cpu;
    private long _memory;

    public SandboxMetrics(string name, IEnumerable<KeyValuePair<string, string>> labels, SandboxTelemetry telemetry, string? apiKey)
    {
        _meter = new Meter("Autobots.Sandbox");
        _meter.CreateObservableGauge("container.cpu.utilization", () => _cpu, unit: "1", description: "CPU use of the computer as a share of one CPU.");
        _meter.CreateObservableGauge("container.memory.usage", () => _memory, unit: "By", description: "Memory use of the computer.");
        var resource = ResourceBuilder.CreateEmpty().AddService(name);
        foreach (var label in labels.Where(l => l.Key.StartsWith("autobots.", StringComparison.Ordinal) && l.Key != SandboxExtensions.Label))
        {
            resource.AddAttributes([new KeyValuePair<string, object>(label.Key.Replace("autobots.", "sandbox.").Replace('-', '_'), label.Value)]);
        }

        _provider = Sdk.CreateMeterProviderBuilder()
            .SetResourceBuilder(resource)
            .AddMeter(_meter.Name)
            .AddOtlpExporter((exporter, reader) =>
            {
                exporter.Endpoint = new Uri(telemetry.HostEndpoint);
                exporter.Protocol = telemetry.Protocol == "grpc" ? OpenTelemetry.Exporter.OtlpExportProtocol.Grpc : OpenTelemetry.Exporter.OtlpExportProtocol.HttpProtobuf;
                if (apiKey is not null)
                {
                    exporter.Headers = $"x-otlp-api-key={apiKey}";
                }

                reader.PeriodicExportingMetricReaderOptions.ExportIntervalMilliseconds = 5000;
            })
            .Build();
    }

    /// <summary>Follows the stats of the container until it stops or the token ends.</summary>
    public async Task FollowAsync(DockerClient docker, string id, ILogger logger, CancellationToken cancellationToken)
    {
        var progress = new Progress<ContainerStatsResponse>(Update);
        try
        {
            await docker.Containers.GetContainerStatsAsync(id, new ContainerStatsParameters { Stream = true }, progress, cancellationToken);
        }
        catch (Exception e) when (e is DockerApiException or HttpRequestException or IOException or OperationCanceledException)
        {
            logger.LogDebug(e, "Stats stream for sandbox {Id} ended.", id);
        }
    }

    private void Update(ContainerStatsResponse stats)
    {
        // Docker counts file cache as used memory. Take it off, as `docker stats` does.
        ulong cache = 0;
        if (stats.MemoryStats.Stats is { } memory && !memory.TryGetValue("inactive_file", out cache))
        {
            memory.TryGetValue("cache", out cache);
        }

        _memory = (long)(stats.MemoryStats.Usage > cache ? stats.MemoryStats.Usage - cache : 0);
        var cpuDelta = (double)stats.CPUStats.CPUUsage.TotalUsage - stats.PreCPUStats.CPUUsage.TotalUsage;
        var systemDelta = (double)stats.CPUStats.SystemUsage - stats.PreCPUStats.SystemUsage;
        if (cpuDelta >= 0 && systemDelta > 0)
        {
            _cpu = cpuDelta / systemDelta * Math.Max(1, stats.CPUStats.OnlineCPUs);
        }
    }

    public void Dispose()
    {
        _provider.Dispose();
        _meter.Dispose();
    }
}
