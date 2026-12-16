using Autobots.Auth;
using Autobots.Auth.Spaces;
using Autobots.Serialization;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Autobots.Api.Integrations;

public static class IntegrationExtensions
{
    public static IServiceCollection AddIntegrationSettings(this IServiceCollection services)
    {
        services.AddHttpClient(IntegrationCatalogSearch.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddScoped<IntegrationCatalogSearch>();
        services.AddHttpClient(GitHubImport.HttpClientName)
            .ConfigureHttpClient(c => c.DefaultRequestHeaders.UserAgent.ParseAdd("Autobots/1.0"))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.TryAddSingleton<GitHubImportOptions>();
        services.AddScoped<GitHubImport>();
        return services.AddScoped<IntegrationService>();
    }

    /// <summary>
    /// Maps the integration routes under <c>/api/spaces/{id}</c>. Only admins may use them: an integration holds secrets,
    /// and a local server is a program that runs on the server.
    /// </summary>
    public static IEndpointRouteBuilder MapIntegrations(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/spaces/{id:guid}")
            .RequireAuthorization(SpacePolicies.Admin)
            .AddEndpointFilter(ClientErrors);

        group.MapGet("/integrations/catalog", (IntegrationService service) => Reply.Ok(service.Catalog()));
        group.MapGet("/integrations/capabilities", (IntegrationCatalogSearch search) => Reply.Ok(new IntegrationCapabilities(search.Enabled)));
        group.MapGet("/integrations/catalog/search", async (string? q, IntegrationCatalogSearch search, CancellationToken ct) =>
            Reply.Ok(await search.SearchAsync(q, ct)));
        group.MapPost("/integrations/github-import", async (Guid id, Body<GitHubImportRequest> request, GitHubImport import, CancellationToken ct) =>
            Reply.Ok(await import.ImportAsync(id, request.Value.Source, ct)));
        group.MapGet("/integrations", async (Guid id, IntegrationService service, CancellationToken ct) =>
            Reply.Ok(await service.ListAsync(id, ct)));
        group.MapPost("/integrations", async (Guid id, Body<IntegrationRequest> request, IntegrationService service, CancellationToken ct) =>
        {
            var created = await service.CreateAsync(id, request, ct);
            return Reply.Created($"/api/spaces/{id}/integrations/{created.Id}", created);
        });
        group.MapDelete("/integrations/{integrationId:guid}", async (Guid id, Guid integrationId, IntegrationService service, CancellationToken ct) =>
        {
            await service.DeleteAsync(id, integrationId, ct);
            return Results.NoContent();
        });
        group.MapPost("/integrations/{integrationId:guid}/test", async (Guid id, Guid integrationId, IntegrationService service, CancellationToken ct) =>
            Reply.Ok(await service.TestAsync(id, integrationId, ct)));
        group.MapPost("/integrations/{integrationId:guid}/oauth", async (Guid id, Guid integrationId, Body<OAuthCompleteRequest> request, IntegrationService service, CancellationToken ct) =>
        {
            await service.CompleteOAuthAsync(id, integrationId, request, ct);
            return Results.NoContent();
        });

        group.MapGet("/bots/{botId:guid}/integrations", async (Guid id, Guid botId, IntegrationService service, CancellationToken ct) =>
            Reply.Ok(await service.ForBotAsync(id, botId, ct)));
        group.MapPut("/bots/{botId:guid}/integrations/{integrationId:guid}", async (Guid id, Guid botId, Guid integrationId, IntegrationService service, CancellationToken ct) =>
        {
            await service.AttachAsync(id, botId, integrationId, ct);
            return Results.NoContent();
        });
        group.MapDelete("/bots/{botId:guid}/integrations/{integrationId:guid}", async (Guid id, Guid botId, Guid integrationId, IntegrationService service, CancellationToken ct) =>
        {
            await service.DetachAsync(id, botId, integrationId, ct);
            return Results.NoContent();
        });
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
