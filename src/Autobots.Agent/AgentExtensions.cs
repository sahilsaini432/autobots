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
        services.AddSingleton<RunExecutor>();
        services.AddSingleton<RunHost>();
        services.AddSingleton<IRunWaker>(sp => sp.GetRequiredService<RunHost>());
        services.AddHostedService(sp => sp.GetRequiredService<RunHost>());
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
}
