using Aspire.Hosting.ApplicationModel;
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

// The supervisor runs the computers on the host and owns the Docker socket. The AppHost builds
// the computer image and hands the exact image reference to the supervisor. Aspire tags a
// Dockerfile image with a generated tag, so the reference is read back from the resource model
// instead of guessed.
var computerImage = builder.AddDockerfile("computer", "../../infra/sandboxes/computer");
if (!computerImage.Resource.TryGetContainerImageName(out var computerImageRef))
{
    throw new InvalidOperationException("The computer image name could not be resolved.");
}

var supervisorToken = Guid.NewGuid().ToString("N");
var supervisor = builder.AddDotnetProject("supervisor", "../Autobots.Supervisor/Autobots.Supervisor.csproj", NoLaunchProfile)
    .WithEnvironment("SANDBOX_SUPERVISOR_TOKEN", supervisorToken)
    .WithEnvironment("Sandbox__Image", computerImageRef)
    .WithSandboxTelemetry(telemetry)
    .WithKestrelUrl()
    .WithHttpHealthCheck("/health", endpointName: "http");
var supervisorUrl = ReferenceExpression.Create($"http://localhost:{supervisor.GetEndpoint("http").Property(EndpointProperty.Port)}");

// The screen capability secret: the api seals and opens the screen tokens, the web app forwards
// the screen routes and asks the api about each one. The browser never holds the secret.
var screenProxySecret = Guid.NewGuid().ToString("N");

var api = builder.AddDotnetProject("api", "../Autobots.Api/Autobots.Api.csproj", NoLaunchProfile)
    .WithReference(database)
    .WaitFor(database)
    .WaitForCompletion(migrator)
    .WithEnvironment("DATA_DIR", dataDir)
    .WithSandboxes(telemetry)
    .WithSupervisor(supervisorUrl, supervisorToken)
    .WithEnvironment("SCREEN_PROXY_SECRET", screenProxySecret)
    .WithKestrelUrl()
    .WithHttpHealthCheck("/health", endpointName: "http");

var worker = builder.AddDotnetProject("worker", "../Autobots.Worker/Autobots.Worker.csproj", NoLaunchProfile)
    .WithReference(database)
    .WaitFor(database)
    .WaitForCompletion(migrator)
    .WithEnvironment("DATA_DIR", dataDir)
    .WithSandboxes(telemetry)
    .WithSupervisor(supervisorUrl, supervisorToken)
    .WithKestrelUrl()
    .WithHttpHealthCheck("/health", endpointName: "http");

var web = builder.AddDotnetProject("web", "../Autobots.Web/Autobots.Web.csproj", NoLaunchProfile)
    .WithReference(api)
    .WaitFor(api)
    .WithExternalHttpEndpoints()
    .WithEnvironment("SCREEN_PROXY_SECRET", screenProxySecret)
    .WithKestrelUrl()
    .WithHttpHealthCheck("/health", endpointName: "http");

// MCP servers. This stack is for local use, so a local MCP server (a program) is allowed. OAuth servers send the person back to the web app.
var webUrl = ReferenceExpression.Create($"http://localhost:{web.GetEndpoint("http").Property(EndpointProperty.Port)}");
foreach (var service in new[] { api, worker })
{
    service.WithEnvironment("Mcp__AllowStdio", "true").WithEnvironment("Mcp__OAuthRedirectBase", webUrl);
}

// Kubernetes computers are off until Sandbox:Kubernetes:Enabled is true (for example the Kubernetes of Docker Desktop).
// The pods use the computer image that the AppHost built; the cluster must see the local images.
if (string.Equals(builder.Configuration["Sandbox:Kubernetes:Enabled"], "true", StringComparison.OrdinalIgnoreCase))
{
    var ns = builder.Configuration["Sandbox:Kubernetes:Namespace"] ?? "default";
    foreach (var service in new[] { api, worker })
    {
        service.WithEnvironment("Sandbox__Kubernetes__Enabled", "true")
            .WithEnvironment("Sandbox__Kubernetes__Namespace", ns)
            .WithEnvironment("Sandbox__Kubernetes__Image", computerImageRef);
    }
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
        return builder.WithSandboxTelemetry(telemetry);
    }

    /// <summary>Tells a process where the computers send their telemetry (<c>SANDBOX_OTLP_ENDPOINT</c>).</summary>
    public static IResourceBuilder<T> WithSandboxTelemetry<T>(this IResourceBuilder<T> builder, SandboxTelemetry? telemetry)
        where T : IResourceWithEnvironment
    {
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

    /// <summary>Tells a process where the supervisor lives and the token it expects.</summary>
    public static IResourceBuilder<T> WithSupervisor<T>(this IResourceBuilder<T> builder, ReferenceExpression url, string token)
        where T : IResourceWithEnvironment =>
        builder
            .WithEnvironment("Sandbox__SupervisorUrl", url)
            .WithEnvironment("Sandbox__SupervisorToken", token);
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
