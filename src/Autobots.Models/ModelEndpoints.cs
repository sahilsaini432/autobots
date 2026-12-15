using Autobots.Serialization;
using System.Security.Claims;
using Autobots.Auth;
using Autobots.Auth.Spaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Autobots.Models;

public static class ModelExtensions
{
    public sealed record TestRequest(string? ModelId);

    public static IServiceCollection AddModels(this IServiceCollection services)
    {
        services.AddDataProtection().SetApplicationName("Autobots").PersistKeysToDbContext<Data.Persistence.AutobotsDbContext>();
        services.AddHttpClient(ConnectionTester.HttpClientName);
        services.AddSingleton<IModelProvider, OpenAiCompatibleProvider>();
        services.AddSingleton<IModelProvider, AnthropicProvider>();
        services.AddSingleton<ModelProviders>();
        services.AddSingleton<SecretProtector>();
        services.AddScoped<ConnectionTester>();
        services.AddScoped<ModelConnectionService>();
        return services;
    }

    /// <summary>
    /// Maps <c>/api/model-providers</c>, <c>/api/model-connections</c>, <c>/api/model-roles</c> (account defaults) and
    /// <c>/api/spaces/{id}/model-roles</c> (space overrides).
    /// </summary>
    public static IEndpointRouteBuilder MapModels(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/model-providers", (ModelProviders providers) => Reply.Ok(providers.List())).RequireAuthorization();

        var connections = app.MapGroup("/api/model-connections").RequireAuthorization().AddEndpointFilter(ClientErrors);
        connections.MapGet("/", async (ClaimsPrincipal user, ModelConnectionService s, CancellationToken ct) =>
            Reply.Ok(await s.ListAsync(AccountId(user), ct)));
        connections.MapPost("/", async (Body<ConnectionRequest> request, ClaimsPrincipal user, ModelConnectionService s, CancellationToken ct) =>
        {
            var created = await s.CreateAsync(AccountId(user), request, ct);
            return Reply.Created($"/api/model-connections/{created.Id}", created);
        });
        connections.MapPut("/{id:guid}", async (Guid id, Body<ConnectionRequest> request, ClaimsPrincipal user, ModelConnectionService s, CancellationToken ct) =>
            Reply.Ok(await s.UpdateAsync(AccountId(user), id, request, ct)));
        connections.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal user, ModelConnectionService s, CancellationToken ct) =>
        {
            await s.DeleteAsync(AccountId(user), id, ct);
            return Results.NoContent();
        });
        connections.MapPost("/{id:guid}/test", async (Guid id, Body<TestRequest>? request, ClaimsPrincipal user, ModelConnectionService s, CancellationToken ct) =>
            Reply.Ok(await s.TestAsync(AccountId(user), id, request?.Value.ModelId, ct)));

        var account = app.MapGroup("/api/model-roles").RequireAuthorization().AddEndpointFilter(ClientErrors);
        account.MapGet("/", async (ClaimsPrincipal user, ModelConnectionService s, CancellationToken ct) =>
            Reply.Ok(await s.AccountRolesAsync(AccountId(user), ct)));
        account.MapPut("/{role}", async (string role, Body<RoleRequest> request, ClaimsPrincipal user, ModelConnectionService s, CancellationToken ct) =>
        {
            await s.SetAccountRoleAsync(AccountId(user), role, request, ct);
            return Results.NoContent();
        });
        account.MapDelete("/{role}", async (string role, ClaimsPrincipal user, ModelConnectionService s, CancellationToken ct) =>
        {
            await s.ClearAccountRoleAsync(AccountId(user), role, ct);
            return Results.NoContent();
        });

        var space = app.MapGroup("/api/spaces/{id:guid}/model-roles").AddEndpointFilter(ClientErrors);
        space.MapGet("/", async (Guid id, ClaimsPrincipal user, ModelConnectionService s, CancellationToken ct) =>
            Reply.Ok(await s.SpaceRolesAsync(id, AccountId(user), ct))).RequireAuthorization(SpacePolicies.Member);
        space.MapPut("/{role}", async (Guid id, string role, Body<RoleRequest> request, ClaimsPrincipal user, ModelConnectionService s, CancellationToken ct) =>
        {
            await s.SetSpaceRoleAsync(id, AccountId(user), role, request, ct);
            return Results.NoContent();
        }).RequireAuthorization(SpacePolicies.Admin);
        space.MapDelete("/{role}", async (Guid id, string role, ModelConnectionService s, CancellationToken ct) =>
        {
            await s.ClearSpaceRoleAsync(id, role, ct);
            return Results.NoContent();
        }).RequireAuthorization(SpacePolicies.Admin);
        return app;
    }

    private static Guid AccountId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);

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
