using Autobots.Agent.Computers;
using Autobots.Agent.Computers.Kubernetes;
using Autobots.Agent.Integrations;
using Autobots.Agent.Pages;
using Autobots.Agent.Push;
using Autobots.Agent.Tools;
using Autobots.Data.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Autobots.Agent;

public static class AgentExtensions
{
    /// <summary>
    /// Adds what a process needs to execute runs: the executor and the host that starts them at once.
    /// The process also needs <c>AddModels()</c> and the database context.
    /// </summary>
    public static IServiceCollection AddAgent(this IServiceCollection services)
    {
        services.TryAddSingleton<RunOptions>();
        services.TryAddSingleton<IChatClientFactory, ModelChatClientFactory>();
        services.AddTools();
        services.AddSingleton<RunExecutor>();
        services.AddSingleton<RunHost>();
        services.AddSingleton<IRunWaker>(sp => sp.GetRequiredService<RunHost>());
        services.AddHostedService(sp => sp.GetRequiredService<RunHost>());
        return services;
    }

    /// <summary>
    /// Adds the built-in tools. Web search stays off until a provider is registered:
    /// the host sets <c>Search:SearxngUrl</c>, or adds its own <see cref="IWebSearchProvider"/>.
    /// </summary>
    public static IServiceCollection AddTools(this IServiceCollection services)
    {
        services.TryAddSingleton<WebToolOptions>();
        services.TryAddSingleton(sp => sp.GetRequiredService<IConfiguration>().GetSection("Push").Get<PushOptions>() ?? new PushOptions());
        services.TryAddSingleton<PushSender>();
        services.AddSingleton<ITool, WebFetchTool>();
        services.AddSingleton<ITool>(sp => new WebSearchTool(sp.GetService<IWebSearchProvider>() ?? SearxngFromConfiguration(sp.GetRequiredService<IConfiguration>())));
        services.AddSingleton<ITool, MemorySearchTool>();
        services.AddSingleton<ITool, MemoryWriteTool>();
        services.AddSingleton<ITool, MemoryForgetTool>();
        services.AddSingleton<IBotToolSource, SkillToolSource>();
        services.AddObjectStore();
        services.AddSingleton<ITool, PageCreateTool>();
        services.AddSingleton<ITool, PageUpdateTool>();
        services.AddSingleton<ITool, PageReadTool>();
        services.AddSingleton<ITool, PagePictureTool>();
        services.AddComputers();
        services.AddIntegrations();
        services.TryAddSingleton<ToolRegistry>();
        return services;
    }

    /// <summary>Adds the MCP client: the connections to servers and the tools that an attached integration gives to a bot.</summary>
    public static IServiceCollection AddIntegrations(this IServiceCollection services)
    {
        services.TryAddSingleton(sp => sp.GetRequiredService<IConfiguration>().GetSection("Mcp").Get<McpOptions>() ?? new McpOptions());
        services.TryAddSingleton<McpConnections>();
        services.AddSingleton<IBotToolSource, McpToolSource>();
        services.TryAddSingleton<WebToolOptions>();
        services.TryAddSingleton<ApiSources>();
        services.AddSingleton<IBotToolSource, ApiToolSource>();
        return services;
    }

    /// <summary>
    /// Adds the shell and file tools of a bot computer. They stay off until the host turns on a provider: <c>docker</c> with
    /// <c>Sandbox:SupervisorUrl</c>, or <c>kubernetes</c> with <c>Sandbox:Kubernetes:Enabled</c>. <c>Sandbox:Provider</c> names the
    /// default provider. A host can also register its own <see cref="SandboxHost"/>.
    /// </summary>
    public static IServiceCollection AddComputers(this IServiceCollection services)
    {
        services.TryAddSingleton<ComputerOptions>();
        services.TryAddSingleton(sp => HostFromConfiguration(sp.GetRequiredService<IConfiguration>()));
        services.TryAddScoped<ComputerService>();
        services.AddSingleton<ITool, ShellTool>();
        services.AddSingleton<ITool, ReadFileTool>();
        services.AddSingleton<ITool, WriteFileTool>();
        services.AddSingleton<ITool, ListFilesTool>();
        services.AddSingleton<ITool, ScreenshotTool>();
        services.AddSingleton<ITool, ClickTool>();
        services.AddSingleton<ITool, TypeTool>();
        services.AddSingleton<ITool, ScrollTool>();
        services.AddSingleton<ITool, EnterComputerModeTool>();
        return services;
    }

    /// <summary>Adds recovery: the sweep for runs without a holder, and the listener for handovers. Only a worker needs it.</summary>
    public static IServiceCollection AddAgentRecovery(this IServiceCollection services)
    {
        services.AddSingleton<RunSweeper>();
        services.AddHostedService(sp => sp.GetRequiredService<RunSweeper>());
        services.AddHostedService<RunWakeListener>();
        services.AddSingleton<ComputerIdleStopper>();
        services.AddHostedService(sp => sp.GetRequiredService<ComputerIdleStopper>());
        services.AddSingleton<ScreenLeaseExpirer>();
        services.AddHostedService(sp => sp.GetRequiredService<ScreenLeaseExpirer>());
        return services;
    }

    private static SandboxHost HostFromConfiguration(IConfiguration configuration)
    {
        var defaultId = configuration["Sandbox:Provider"]?.Trim().ToLowerInvariant();
        List<ISandboxProvider> providers = [];
        if (SupervisorFromConfiguration(configuration, defaultId) is { } docker)
        {
            providers.Add(docker);
        }

        if (KubernetesFromConfiguration(configuration, defaultId) is { } kubernetes)
        {
            providers.Add(kubernetes);
        }

        return new SandboxHost(providers, defaultId);
    }

    private static SupervisorSandboxProvider? SupervisorFromConfiguration(IConfiguration configuration, string? defaultId)
    {
        var url = configuration["Sandbox:SupervisorUrl"];
        if (defaultId != SupervisorSandboxProvider.ProviderId && string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var supervisorUrl))
        {
            throw new InvalidOperationException(
                "Sandbox:Provider is docker, but Sandbox:SupervisorUrl is not set. The computers live behind the supervisor.");
        }

        return new SupervisorSandboxProvider(new SupervisorSandboxOptions
        {
            SupervisorUrl = supervisorUrl,
            SupervisorToken = configuration["Sandbox:SupervisorToken"] ?? "",
        });
    }

    private static KubernetesSandboxProvider? KubernetesFromConfiguration(IConfiguration configuration, string? defaultId)
    {
        var options = configuration.GetSection("Sandbox:Kubernetes").Get<KubernetesSandboxOptions>() ?? new KubernetesSandboxOptions();
        if (!options.Enabled && defaultId != KubernetesSandboxProvider.ProviderId)
        {
            return null;
        }

        options.OtlpEndpoint ??= configuration["SANDBOX_OTLP_ENDPOINT"];
        options.OtlpProtocol ??= configuration["SANDBOX_OTLP_PROTOCOL"];
        options.OtlpHeaders ??= configuration["SANDBOX_OTLP_HEADERS"];
        // In a pod the provider uses the service account of the pod; on a host it uses the kubeconfig file.
        var config = k8s.KubernetesClientConfiguration.IsInCluster()
            ? k8s.KubernetesClientConfiguration.InClusterConfig()
            : k8s.KubernetesClientConfiguration.BuildConfigFromConfigFile();
        if (string.IsNullOrWhiteSpace(options.Namespace))
        {
            options.Namespace = string.IsNullOrWhiteSpace(config.Namespace) ? "default" : config.Namespace;
        }

        return new KubernetesSandboxProvider(new k8s.Kubernetes(config), options);
    }

    private static SearxngSearchProvider? SearxngFromConfiguration(IConfiguration configuration) =>
        Uri.TryCreate(configuration["Search:SearxngUrl"], UriKind.Absolute, out var uri)
            ? new SearxngSearchProvider(new HttpClient { Timeout = TimeSpan.FromSeconds(20) }, uri)
            : null;
}
