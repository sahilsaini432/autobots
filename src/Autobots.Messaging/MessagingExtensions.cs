using System.Security.Claims;
using Autobots.Auth;
using Autobots.Auth.Spaces;
using Autobots.Messaging.Discord;
using Autobots.Messaging.GitHub;
using Autobots.Messaging.Teams;
using Autobots.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Autobots.Messaging;

public static class MessagingExtensions
{
    /// <summary>
    /// Adds what the API needs to connect a bot to a messaging app: the catalog, the providers and the service.
    /// Nothing connects to an app until a person saves a credential.
    /// </summary>
    public static IServiceCollection AddMessaging(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(configuration.GetSection("Messaging:Discord").Get<DiscordOptions>() ?? new DiscordOptions());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IMessagingProvider, DiscordProvider>());
        services.AddHttpClient(TeamsProvider.HttpClientName);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IMessagingProvider, TeamsProvider>());
        services.AddHttpClient(GitHubProvider.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IMessagingProvider, GitHubProvider>());
        services.TryAddSingleton<MessagingProviders>();
        services.AddScoped<MessagingService>();
        services.TryAddSingleton<MessagingRelay>();
        services.AddScoped<GitHubWebhook>();
        return services;
    }

    /// <summary>
    /// Adds the host that holds the connections and relays messages. Only a worker needs it.
    /// The process also needs <c>AddModels()</c> and <c>AddAgent()</c>.
    /// </summary>
    public static IServiceCollection AddMessagingHost(this IServiceCollection services)
    {
        services.TryAddSingleton<MessagingOptions>();
        services.AddSingleton<MessagingHost>();
        services.AddHostedService(sp => sp.GetRequiredService<MessagingHost>());
        services.AddHostedService<MessagingListener>();
        return services;
    }

    /// <summary>Maps <c>/api/messaging-apps</c> and <c>/api/spaces/{id}/bots/{botId}/messaging</c>. Only admins of the space may change a connection.</summary>
    public static IEndpointRouteBuilder MapMessaging(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/messaging-apps", () => Reply.Ok(MessagingCatalog.All)).RequireAuthorization();

        var group = app.MapGroup("/api/spaces/{id:guid}/bots/{botId:guid}/messaging")
            .RequireAuthorization(SpacePolicies.Admin)
            .AddEndpointFilter(ClientErrors);
        group.MapGet("/", async (Guid id, Guid botId, MessagingService service, CancellationToken ct) =>
            Reply.Ok(await service.ListAsync(id, botId, ct)));
        group.MapPut("/{provider}", async (Guid id, Guid botId, string provider, Body<ConnectRequest> request, ClaimsPrincipal user, MessagingService service, CancellationToken ct) =>
            Reply.Ok(await service.ConnectAsync(id, Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!), botId, provider, request, ct)));
        group.MapDelete("/{provider}", async (Guid id, Guid botId, string provider, MessagingService service, CancellationToken ct) =>
        {
            await service.DisconnectAsync(id, botId, provider, ct);
            return Results.NoContent();
        });
        group.MapGet("/{provider}/notifications", async (Guid id, Guid botId, string provider, ClaimsPrincipal user, MessagingService service, CancellationToken ct) =>
        {
            var accountId = Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
            return Reply.Ok(new
            {
                selectedThreadId = await service.NotificationDestinationAsync(id, accountId, botId, provider, ct),
                conversations = await service.DestinationsAsync(id, accountId, botId, provider, ct),
            });
        });
        group.MapPut("/{provider}/notifications", async (Guid id, Guid botId, string provider, Body<NotificationDestinationRequest> request, ClaimsPrincipal user, MessagingService service, CancellationToken ct) =>
        {
            await service.SetNotificationDestinationAsync(id, Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!), botId, provider, request, ct);
            return Results.NoContent();
        });
        app.MapPost("/api/bots/{botId:guid}/messaging/github/webhook",
            (Guid botId, HttpRequest request, GitHubWebhook webhook, CancellationToken ct) => webhook.ReceiveAsync(botId, request, ct))
            .AllowAnonymous();
        return app;
    }

    private static async ValueTask<object?> ClientErrors(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        catch (ClientException e)
        {
            return Reply.Json(new { error = e.Message }, e.StatusCode);
        }
    }
}
