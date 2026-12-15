using Autobots.AppHost;

var builder = DistributedApplication.CreateBuilder(args);

// One setting points the stack at another Postgres; otherwise a container keeps the data.
var database = builder.Configuration["ConnectionStrings:autobots"] is not null
    ? builder.AddConnectionString("autobots")
    : builder.AddPostgres("postgres").WithDataVolume().WithPgWeb().AddDatabase("autobots");

// api and worker run as host processes, so DATA_DIR is one shared folder (a volume only fits containers).
var dataDir = Path.Combine(builder.AppHostDirectory, ".data");
Directory.CreateDirectory(dataDir);

// Applies the schema, then exits. api and worker start only after it finishes.
var migrator = builder.AddDotnetProject("migrator", "../Autobots.Data.Migrator/Autobots.Data.Migrator.csproj")
    .WithReference(database)
    .WaitFor(database);

// The api and the worker run the tools of a bot in Docker computers. The computers send telemetry to the dashboard.
var telemetry = SandboxTelemetry.From(builder.Configuration);

var api = builder.AddDotnetProject("api", "../Autobots.Api/Autobots.Api.csproj", NoLaunchProfile)
    .WithReference(database)
    .WaitFor(database)
    .WaitForCompletion(migrator)
    .WithEnvironment("DATA_DIR", dataDir)
    .WithSandboxes(telemetry)
    .WithKestrelUrl()
    .WithHttpHealthCheck("/health", endpointName: "http");

var worker = builder.AddDotnetProject("worker", "../Autobots.Worker/Autobots.Worker.csproj", NoLaunchProfile)
    .WithReference(database)
    .WaitFor(database)
    .WaitForCompletion(migrator)
    .WithEnvironment("DATA_DIR", dataDir)
    .WithSandboxes(telemetry)
    .WithKestrelUrl()
    .WithHttpHealthCheck("/health", endpointName: "http");

var web = builder.AddDotnetProject("web", "../Autobots.Web/Autobots.Web.csproj", NoLaunchProfile)
    .WithReference(api)
    .WaitFor(api)
    .WithExternalHttpEndpoints()
    .WithKestrelUrl()
    .WithHttpHealthCheck("/health", endpointName: "http");

// MCP servers. This stack is for local use, so a local MCP server (a program) is allowed. OAuth servers send the person back to the web app.
var webUrl = ReferenceExpression.Create($"http://localhost:{web.GetEndpoint("http").Property(EndpointProperty.Port)}");
foreach (var service in new[] { api, worker })
{
    service.WithEnvironment("Mcp__AllowStdio", "true").WithEnvironment("Mcp__OAuthRedirectBase", webUrl);
}

builder.AddSandboxes();

builder.Build().Run();

// The AppHost owns ports and URLs. A launch profile (Visual Studio writes one) would make dotnet run bind its own ports.
static void NoLaunchProfile(ProjectResourceOptions options) => options.ExcludeLaunchProfile = true;

internal static class SandboxEnvironment
{
    /// <summary>Turns on the Docker computer and tells it where to send telemetry (<c>SANDBOX_OTLP_ENDPOINT</c>).</summary>
    public static IResourceBuilder<T> WithSandboxes<T>(this IResourceBuilder<T> builder, SandboxTelemetry? telemetry)
        where T : IResourceWithEnvironment
    {
        builder.WithEnvironment("Sandbox__Provider", "docker");
        if (telemetry is not null)
        {
            builder.WithEnvironment("SANDBOX_OTLP_ENDPOINT", telemetry.Endpoint).WithEnvironment("SANDBOX_OTLP_PROTOCOL", telemetry.Protocol);
            if (telemetry.Headers is not null)
            {
                builder.WithEnvironment("SANDBOX_OTLP_HEADERS", telemetry.Headers);
            }
        }

        return builder;
    }
}

internal static class KestrelExtensions
{
    /// <summary>Gives the project one HTTP endpoint and tells Kestrel the full URL to bind (Aspire only sets the port). No proxy, so Kestrel owns the port.</summary>
    public static IResourceBuilder<T> WithKestrelUrl<T>(this IResourceBuilder<T> builder)
        where T : IResourceWithEndpoints, IResourceWithEnvironment
    {
        var endpoint = builder.WithHttpEndpoint(env: "PORT", isProxied: false).GetEndpoint("http");
        return builder
            .WithEnvironment("ASPNETCORE_URLS", ReferenceExpression.Create($"http://localhost:{endpoint.Property(EndpointProperty.Port)}"))
            // Visual Studio gives the AppHost a hosting startup assembly that child processes cannot load.
            .WithEnvironment("ASPNETCORE_PREVENTHOSTINGSTARTUP", "true");
    }
}
