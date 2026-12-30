using Aspire.Hosting.ApplicationModel;
using Autobots.AppHost;

var builder = DistributedApplication.CreateBuilder(args);

// dotnet run is the self-host on one machine: host processes, Docker computers and the sandbox view of the dashboard.
// aspire publish writes a Docker Compose file instead, with the Aspire dashboard.
var publishing = builder.ExecutionContext.IsPublishMode;
if (publishing)
{
    Deploy.AddCompose(builder);
}

// One setting points the stack at another Postgres; otherwise a container keeps the data.
// The container names and the volume name are fixed and the containers outlive the AppHost, so every checkout
// and worktree on this machine shares one database and one set of settings.
IResourceBuilder<IResourceWithConnectionString> database;
if (builder.Configuration["ConnectionStrings:autobots"] is not null)
{
    database = builder.AddConnectionString("autobots");
}
else
{
    var postgres = builder.AddPostgres("postgres").WithDataVolume("autobots-postgres");
    if (!publishing)
    {
        postgres.WithContainerName("autobots-postgres").WithLifetime(ContainerLifetime.Persistent).WithHostPort(6432)
            .WithPgWeb(pgweb => pgweb.WithContainerName("autobots-pgweb").WithLifetime(ContainerLifetime.Persistent).WithHostPort(6062));
    }

    database = postgres.AddDatabase("autobots");
}

// Applies the schema, then exits. api and worker start only after it finishes.
var migrator = builder.AddDotnetProject("migrator", "../Autobots.Data.Migrator/Autobots.Data.Migrator.csproj")
    .WithReference(database)
    .WaitFor(database);

// The api and the worker run the tools of a bot in Docker computers. The computers send telemetry to the dashboard.
var telemetry = publishing ? null : SandboxTelemetry.From(builder.Configuration);

// The computer images, with commas between them. The first is the default, and a new bot can choose another. The
// supervisor refreshes them at startup. To use a local build, set the parameter computer-image to a local tag that is
// not published to a registry.
var computerImageName = builder.AddParameter("computer-image", "ghcr.io/sahilsaini432/dev-box:latest,ghcr.io/sahilsaini432/basic-box:latest", publishValueAsDefault: true);
var computerImage = ReferenceExpression.Create($"{computerImageName}");

// Secrets stay out of the published files: there they are parameters that the self-hoster sets.
var screenProxySecret = Secret(builder, "screen-proxy-secret");

// The supervisor runs the computers with Docker.
var supervisorToken = Secret(builder, "supervisor-token");
var supervisor = builder.AddDotnetProject("supervisor", "../Autobots.Supervisor/Autobots.Supervisor.csproj", NoLaunchProfile)
    .WithEnvironment("SANDBOX_SUPERVISOR_TOKEN", supervisorToken)
    .WithEnvironment("Sandbox__Image", computerImage)
    .WithSandboxTelemetry(telemetry)
    .WithKestrelUrl(7091)
    .WithHttpHealthCheck("/health", endpointName: "http");
if (publishing)
{
    // Computers join the compose network, so api and web reach a screen by the computer name.
    supervisor.WithDockerSocket().WithEnvironment("Sandbox__Network", Deploy.ComposeNetwork);
}

var supervisorEndpoint = supervisor.GetEndpoint("http");
var supervisorUrl = publishing
    ? ReferenceExpression.Create($"{supervisorEndpoint}")
    : ReferenceExpression.Create($"http://localhost:{supervisorEndpoint.Property(EndpointProperty.Port)}");

var api = builder.AddDotnetProject("api", "../Autobots.Api/Autobots.Api.csproj", NoLaunchProfile)
    .WithReference(database)
    .WaitFor(database)
    .WaitForCompletion(migrator)
    .WithEnvironment("SCREEN_PROXY_SECRET", screenProxySecret)
    .WithEnvironment("Sandbox__Image", computerImage)
    .WithKestrelUrl(6001)
    .WithHttpHealthCheck("/health", endpointName: "http");

var worker = builder.AddDotnetProject("worker", "../Autobots.Worker/Autobots.Worker.csproj", NoLaunchProfile)
    .WithReference(database)
    .WaitFor(database)
    .WaitForCompletion(migrator)
    .WithKestrelUrl(6051)
    .WithHttpHealthCheck("/health", endpointName: "http");

var web = builder.AddDotnetProject("web", "../Autobots.Web/Autobots.Web.csproj", NoLaunchProfile)
    .WithReference(api)
    .WaitFor(api)
    .WithExternalHttpEndpoints()
    .WithEnvironment("SCREEN_PROXY_SECRET", screenProxySecret)
    .WithKestrelUrl(6061)
    .WithHttpHealthCheck("/health", endpointName: "http");

foreach (var service in new[] { api, worker })
{
    service.WithSandboxes(telemetry).WithSupervisor(supervisorUrl, supervisorToken);

    if (publishing)
    {
        service.WithData();
    }
    else
    {
        // api and worker run as host processes, so DATA_DIR is one shared folder (a volume only fits containers).
        var dataDir = Path.Combine(builder.AppHostDirectory, ".data");
        Directory.CreateDirectory(dataDir);
        service.WithEnvironment("DATA_DIR", dataDir);
    }
}

if (publishing)
{
    // The public host name of the web app: passkeys and MCP OAuth need the address that the browser sees.
    var publicHost = builder.AddParameter("public-host", "localhost", publishValueAsDefault: true);
    foreach (var service in new[] { api, worker })
    {
        service.WithEnvironment("Passkeys__ServerDomain", publicHost)
            .WithEnvironment("Passkeys__Origins", ReferenceExpression.Create($"https://{publicHost}"))
            .WithEnvironment("Mcp__OAuthRedirectBase", ReferenceExpression.Create($"https://{publicHost}"));
    }
}
else
{
    // MCP servers. This stack is for local use, so a local MCP server (a program) is allowed. OAuth servers send the person back to the web app.
    var webUrl = ReferenceExpression.Create($"http://localhost:{web.GetEndpoint("http").Property(EndpointProperty.Port)}");
    foreach (var service in new[] { api, worker })
    {
        service.WithEnvironment("Mcp__AllowStdio", "true").WithEnvironment("Mcp__OAuthRedirectBase", webUrl);
    }

    builder.AddSandboxes();
}

builder.Build().Run();

// The AppHost owns ports and URLs. A launch profile (Visual Studio writes one) would make dotnet run bind its own ports.
static void NoLaunchProfile(ProjectResourceOptions options) => options.ExcludeLaunchProfile = true;

// A new random value for each run; a parameter that the self-hoster sets in a published stack.
static ReferenceExpression Secret(IDistributedApplicationBuilder builder, string name) =>
    builder.ExecutionContext.IsPublishMode
        ? ReferenceExpression.Create($"{builder.AddParameter(name, secret: true)}")
        : ReferenceExpression.Create($"{Guid.NewGuid().ToString("N")}");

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
    public static IResourceBuilder<T> WithSupervisor<T>(this IResourceBuilder<T> builder, ReferenceExpression url, ReferenceExpression token)
        where T : IResourceWithEnvironment =>
        builder
            .WithEnvironment("Sandbox__SupervisorUrl", url)
            .WithEnvironment("Sandbox__SupervisorToken", token);
}

internal static class KestrelExtensions
{
    /// <summary>
    /// Gives the project one HTTP endpoint and tells Kestrel the full URL to bind (Aspire only sets the port). No proxy, so
    /// Kestrel owns the port. The port is fixed, so the address stays the same on each run. In a container the project
    /// listens on every address of port 8080.
    /// </summary>
    public static IResourceBuilder<T> WithKestrelUrl<T>(this IResourceBuilder<T> builder, int port)
        where T : IResourceWithEndpoints, IResourceWithEnvironment
    {
        if (builder.ApplicationBuilder.ExecutionContext.IsPublishMode)
        {
            return builder.WithHttpEndpoint(targetPort: 8080, name: "http").WithEnvironment("ASPNETCORE_URLS", "http://+:8080");
        }

        var endpoint = builder.WithHttpEndpoint(port: port, env: "PORT", isProxied: false).GetEndpoint("http");
        return builder
            .WithEnvironment("ASPNETCORE_URLS", ReferenceExpression.Create($"http://localhost:{endpoint.Property(EndpointProperty.Port)}"))
            // Visual Studio gives the AppHost a hosting startup assembly that child processes cannot load.
            .WithEnvironment("ASPNETCORE_PREVENTHOSTINGSTARTUP", "true");
    }
}
