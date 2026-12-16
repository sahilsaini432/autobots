// The Kubernetes volume API is marked for evaluation in Aspire 17. The publish mode needs it for the shared data volume.
#pragma warning disable ASPIRECOMPUTE002

using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Docker.Resources.ServiceNodes;
using Aspire.Hosting.Kubernetes;
using Aspire.Hosting.Kubernetes.Resources;

namespace Autobots.AppHost;

/// <summary>Where <c>aspire publish</c> sends the stack. <c>Deploy:Target</c> picks it.</summary>
internal enum DeployTarget
{
    Compose,
    Kubernetes,
}

/// <param name="Data">The shared volume of api and worker in Kubernetes.</param>
internal sealed record DeployEnvironment(DeployTarget Target, IResourceBuilder<KubernetesPersistentVolumeResource>? Data);

/// <summary>The publish mode of the AppHost: a Docker Compose file or a Helm chart, each with the Aspire dashboard.</summary>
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

    /// <summary>The service account that lets api and worker make computer pods.</summary>
    private const string ComputerAccount = "autobots-computers";

    public static DeployEnvironment AddTarget(IDistributedApplicationBuilder builder)
    {
        if (string.Equals(builder.Configuration["Deploy:Target"], "kubernetes", StringComparison.OrdinalIgnoreCase))
        {
            var cluster = builder.AddKubernetesEnvironment("kubernetes").WithDashboard(true);
            // api and worker can run on different nodes, so the volume must allow writes from many nodes.
            var data = cluster.AddPersistentVolume(DataVolume).WithAccessMode(PersistentVolumeAccessMode.ReadWriteMany);
            return new DeployEnvironment(DeployTarget.Kubernetes, data);
        }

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
        return new DeployEnvironment(DeployTarget.Compose, null);
    }

    /// <summary>Mounts the shared data volume at <see cref="DataPath"/> and sets <c>DATA_DIR</c>.</summary>
    public static IResourceBuilder<T> WithData<T>(this IResourceBuilder<T> project, DeployEnvironment environment)
        where T : IComputeResource, IResourceWithEnvironment
    {
        if (environment.Data is { } data)
        {
            return project.WithPersistentVolume(data, DataPath, "DATA_DIR", isReadOnly: false);
        }

        return project
            .WithEnvironment("DATA_DIR", DataPath)
            .PublishAsDockerComposeService((_, service) => service.Volumes.Add(new Volume { Name = DataVolume, Type = "volume", Source = DataVolume, Target = DataPath }));
    }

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

    /// <summary>Lets the pods of the project make, run and delete computer pods and their volumes in their namespace.</summary>
    public static IResourceBuilder<T> WithComputerRights<T>(this IResourceBuilder<T> project, bool addAccount)
        where T : IComputeResource, IResourceWithEnvironment =>
        project.PublishAsKubernetesService(resource =>
        {
            resource.Workload!.PodTemplate.Spec.ServiceAccountName = ComputerAccount;
            if (!addAccount)
            {
                return;
            }

            resource.AdditionalResources.Add(new ServiceAccountV1 { Metadata = { Name = ComputerAccount } });
            var role = new Role { Metadata = { Name = ComputerAccount } };
            role.Rules.Add(Rule([""], ["pods"], ["get", "list", "watch", "create", "delete"]));
            role.Rules.Add(Rule([""], ["pods/exec"], ["create", "get"]));
            role.Rules.Add(Rule([""], ["pods/log"], ["get"]));
            role.Rules.Add(Rule([""], ["persistentvolumeclaims"], ["get", "list", "create", "delete"]));
            resource.AdditionalResources.Add(role);
            var binding = new RoleBinding
            {
                Metadata = { Name = ComputerAccount },
                RoleRef = new RoleRefV1 { ApiGroup = "rbac.authorization.k8s.io", Kind = "Role", Name = ComputerAccount },
            };
            binding.Subjects.Add(new SubjectV1 { Kind = "ServiceAccount", Name = ComputerAccount });
            resource.AdditionalResources.Add(binding);
        });

    private static PolicyRuleV1 Rule(string[] groups, string[] resources, string[] verbs)
    {
        var rule = new PolicyRuleV1();
        rule.ApiGroups.AddRange(groups);
        rule.Resources.AddRange(resources);
        rule.Verbs.AddRange(verbs);
        return rule;
    }
}
