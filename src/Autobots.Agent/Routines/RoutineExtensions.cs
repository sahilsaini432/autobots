using Autobots.Data.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Autobots.Agent.Routines;

public static class RoutineExtensions
{
    /// <summary>Adds the scheduler that starts due routines. Only a worker needs it. The process also needs <c>AddAgent()</c>.</summary>
    public static IServiceCollection AddRoutineScheduler(this IServiceCollection services)
    {
        services.TryAddScoped<ISignalPublisher, PostgresSignalPublisher>();
        services.AddSingleton<RoutineScheduler>();
        services.AddHostedService(sp => sp.GetRequiredService<RoutineScheduler>());
        return services;
    }
}
