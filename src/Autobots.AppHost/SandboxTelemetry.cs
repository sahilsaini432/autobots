using Microsoft.Extensions.Configuration;

namespace Autobots.AppHost;

/// <summary>Where a bot computer sends its telemetry: the OTLP endpoint of the Aspire dashboard, as a container sees it.</summary>
/// <param name="Endpoint">The URL that a container can reach.</param>
/// <param name="Protocol"><c>grpc</c> or <c>http/protobuf</c>.</param>
/// <param name="Headers">The API key header, as <c>name=value</c>, or null.</param>
/// <param name="HostEndpoint">The same endpoint as the AppHost itself reaches it.</param>
public sealed record SandboxTelemetry(string Endpoint, string Protocol, string? Headers, string HostEndpoint)
{
    public static SandboxTelemetry? From(IConfiguration configuration)
    {
        // The HTTP endpoint is the better choice: a container needs no HTTP/2 setup for it.
        var http = First(configuration, "ASPIRE_DASHBOARD_OTLP_HTTP_ENDPOINT_URL", "DOTNET_DASHBOARD_OTLP_HTTP_ENDPOINT_URL");
        var grpc = First(configuration, "ASPIRE_DASHBOARD_OTLP_ENDPOINT_URL", "DOTNET_DASHBOARD_OTLP_ENDPOINT_URL");
        var (url, protocol) = http is not null ? (http, "http/protobuf") : (grpc, "grpc");
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return null;
        }

        var key = configuration["AppHost:OtlpApiKey"];
        var inside = new UriBuilder(uri) { Host = IsLocal(uri.Host) ? "host.docker.internal" : uri.Host }.Uri.ToString();
        return new SandboxTelemetry(inside, protocol, string.IsNullOrEmpty(key) ? null : $"x-otlp-api-key={key}", uri.ToString());
    }

    private static string? First(IConfiguration configuration, params string[] names) =>
        names.Select(n => configuration[n]).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

    private static bool IsLocal(string host) => host is "localhost" or "127.0.0.1" or "::1" or "[::1]";
}
