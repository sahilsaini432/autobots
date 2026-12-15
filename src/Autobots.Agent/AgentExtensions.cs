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
        services.TryAddSingleton<ToolRegistry>();
        return services;
    }

    /// <summary>Adds recovery: the sweep for runs without a holder, and the listener for handovers. Only a worker needs it.</summary>
    public static IServiceCollection AddAgentRecovery(this IServiceCollection services)
    {
        services.AddSingleton<RunSweeper>();
        services.AddHostedService(sp => sp.GetRequiredService<RunSweeper>());
        services.AddHostedService<RunWakeListener>();
        return services;
    }

    private static SearxngSearchProvider? SearxngFromConfiguration(IConfiguration configuration) =>
        Uri.TryCreate(configuration["Search:SearxngUrl"], UriKind.Absolute, out var uri)
            ? new SearxngSearchProvider(new HttpClient { Timeout = TimeSpan.FromSeconds(20) }, uri)
            : null;
}
