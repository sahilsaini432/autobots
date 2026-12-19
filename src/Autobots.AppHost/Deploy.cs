using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Docker.Resources.ServiceNodes;

namespace Autobots.AppHost;

/// <summary>The publish mode of the AppHost: a Docker Compose file with the Aspire dashboard.</summary>
internal static class Deploy
{
    /// <summary>The compose project name. Docker names the network of the project after it.</summary>
    public const string ComposeProject = "autobots";

    /// <summary>The Docker name of the compose network: the project name and the network that the publisher adds.</summary>
    public const string ComposeNetwork = ComposeProject + "_aspire";

    /// <summary>The port of the web app on the host loopback. A reverse proxy on the host gives it HTTPS.</summary>
    public const int WebPort = 8080;

    /// <summary>The port of the Aspire dashboard on the host loopback. Reach it through an SSH tunnel.</summary>
    public const int DashboardPort = 18888;

    /// <summary>The folder of the files that api and worker keep (attachments, page pictures).</summary>
    public const string DataPath = "/data";

    private const string DataVolume = "autobots-data";

    public static void AddCompose(IDistributedApplicationBuilder builder) =>
        builder.AddDockerComposeEnvironment("compose")
            .WithDashboard(true)
            .ConfigureComposeFile(file =>
            {
                file.Name = ComposeProject;
                file.AddVolume(new Volume { Name = DataVolume });
                // Only the host reaches the web app and the dashboard: the web app through a reverse proxy with HTTPS,
                // the dashboard through an SSH tunnel.
                file.Services["web"].Ports = [$"127.0.0.1:{WebPort}:8080"];
                file.Services["compose-dashboard"].Ports = [$"127.0.0.1:{DashboardPort}:18888"];
            });

    /// <summary>Mounts the shared data volume at <see cref="DataPath"/> and sets <c>DATA_DIR</c>.</summary>
    public static IResourceBuilder<T> WithData<T>(this IResourceBuilder<T> project)
        where T : IComputeResource, IResourceWithEnvironment =>
        project
            .WithEnvironment("DATA_DIR", DataPath)
            .PublishAsDockerComposeService((_, service) => service.Volumes.Add(new Volume { Name = DataVolume, Type = "volume", Source = DataVolume, Target = DataPath }));

    /// <summary>
    /// Gives the supervisor the Docker socket of the host. The socket belongs to root, so the supervisor runs as root;
    /// access to the socket is root access already.
    /// </summary>
    public static IResourceBuilder<T> WithDockerSocket<T>(this IResourceBuilder<T> supervisor)
        where T : IComputeResource, IResourceWithEnvironment =>
        supervisor.PublishAsDockerComposeService((_, service) =>
        {
            service.User = "root";
            service.Volumes.Add(new Volume { Name = "docker-socket", Type = "bind", Source = "/var/run/docker.sock", Target = "/var/run/docker.sock" });
        });
}
