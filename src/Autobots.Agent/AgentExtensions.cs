using Autobots.Agent.Computers;
using Autobots.Agent.Integrations;
using Autobots.Agent.Tools;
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
        services.AddSingleton<ITool, WebFetchTool>();
        services.AddSingleton<ITool>(sp => new WebSearchTool(sp.GetService<IWebSearchProvider>() ?? SearxngFromConfiguration(sp.GetRequiredService<IConfiguration>())));
        services.AddSingleton<ITool, MemoryReadTool>();
        services.AddSingleton<ITool, MemoryWriteTool>();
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
        return services;
    }

    /// <summary>
    /// Adds the shell and file tools of a bot computer. They stay off until the host sets <c>Sandbox:Provider</c> to <c>docker</c>,
    /// or registers its own <see cref="SandboxHost"/>.
    /// </summary>
    public static IServiceCollection AddComputers(this IServiceCollection services)
    {
        services.TryAddSingleton<ComputerOptions>();
        services.TryAddSingleton(sp => new SandboxHost(SupervisorFromConfiguration(sp.GetRequiredService<IConfiguration>())));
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

    private static SupervisorSandboxProvider? SupervisorFromConfiguration(IConfiguration configuration)
    {
        if (!string.Equals(configuration["Sandbox:Provider"], "docker", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (!Uri.TryCreate(configuration["Sandbox:SupervisorUrl"], UriKind.Absolute, out var url))
        {
            throw new InvalidOperationException(
                "Sandbox:Provider is docker, but Sandbox:SupervisorUrl is not set. The computers live behind the supervisor.");
        }

        return new SupervisorSandboxProvider(new SupervisorSandboxOptions
        {
            SupervisorUrl = url,
            SupervisorToken = configuration["Sandbox:SupervisorToken"] ?? "",
        });
    }

    private static SearxngSearchProvider? SearxngFromConfiguration(IConfiguration configuration) =>
        Uri.TryCreate(configuration["Search:SearxngUrl"], UriKind.Absolute, out var uri)
            ? new SearxngSearchProvider(new HttpClient { Timeout = TimeSpan.FromSeconds(20) }, uri)
            : null;
}
