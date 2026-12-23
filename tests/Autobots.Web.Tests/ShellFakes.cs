using Autobots.Web.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Autobots.Web.Tests;

internal static class ShellFakes
{
    /// <summary>Fakes the clients that every signed-in page reads for the sidebar and the settings nav. A test registers its own fake after this call to replace one.</summary>
    public static IServiceCollection AddShellFakes(this IServiceCollection services)
    {
        services.AddScoped<IBotApiClient>(_ => new FakeBotApiClient());
        services.AddScoped<IGroupApiClient>(_ => new FakeGroupApiClient());
        services.AddScoped<IChatApiClient>(_ => new FakeChatApiClient());
        services.AddScoped<IComputerApiClient>(_ => new FakeComputerApiClient());
        services.AddScoped<IKnowledgeApiClient>(_ => new FakeKnowledgeApiClient());
        services.AddScoped<IIntegrationApiClient>(_ => new FakeIntegrationApiClient());
        services.AddScoped<IModelApiClient>(_ => new FakeModels());
        services.AddScoped<INotificationApiClient>(_ => new FakeNotificationApiClient());
        return services;
    }
}
