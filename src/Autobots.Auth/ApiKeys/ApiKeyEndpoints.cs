using Autobots.Serialization;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Autobots.Auth.ApiKeys;

internal static class ApiKeyEndpoints
{
    public sealed record CreateKeyRequest(string? Name);

    public static void Map(IEndpointRouteBuilder app)
    {
        var keys = app.MapGroup("/api/api-keys").RequireAuthorization().AddEndpointFilter(ClientErrors);
        keys.MapGet("/", async (ClaimsPrincipal user, ApiKeyService service, CancellationToken ct) =>
            Reply.Ok(await service.ListAsync(AccountId(user), ct)));
        keys.MapPost("/", async (Body<CreateKeyRequest> request, ClaimsPrincipal user, ApiKeyService service, CancellationToken ct) =>
        {
            var created = await service.CreateAsync(AccountId(user), request.Value.Name, ct);
            return Reply.Created($"/api/api-keys/{created.Id}", created);
        });
        keys.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal user, ApiKeyService service, CancellationToken ct) =>
        {
            await service.RevokeAsync(AccountId(user), id, ct);
            return Results.NoContent();
        });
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
