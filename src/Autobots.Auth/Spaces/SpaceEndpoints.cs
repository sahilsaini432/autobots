using Autobots.Serialization;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Autobots.Auth.Spaces;

internal static class SpaceEndpoints
{
    public sealed record CreateSpaceRequest(string? Name);

    public sealed record InviteRequest(string? Email, string? Role);

    public sealed record RoleRequest(string? Role);

    public static void Map(IEndpointRouteBuilder app)
    {
        var spaces = app.MapGroup("/api/spaces").RequireAuthorization().AddEndpointFilter(ClientErrors);
        spaces.MapGet("/", async (ClaimsPrincipal user, SpaceService service, CancellationToken ct) =>
            Reply.Ok(await service.ListAsync(AccountId(user), ct)));
        spaces.MapPost("/", async (Body<CreateSpaceRequest> request, ClaimsPrincipal user, SpaceService service, CancellationToken ct) =>
        {
            var space = await service.CreateAsync(AccountId(user), request.Value.Name, ct);
            return Reply.Created($"/api/spaces/{space.Id}", space);
        });

        var members = spaces.MapGroup("/{id:guid}/members");
        members.MapPost("/", async (Guid id, Body<InviteRequest> request, ClaimsPrincipal user, SpaceService service, CancellationToken ct) =>
            Reply.Created($"/api/spaces/{id}/members", await service.InviteAsync(id, AccountId(user), request.Value.Email, request.Value.Role, ct)))
            .RequireAuthorization(SpacePolicies.Admin);
        members.MapPatch("/{accountId:guid}", async (Guid id, Guid accountId, Body<RoleRequest> request, ClaimsPrincipal user, SpaceService service, CancellationToken ct) =>
            Reply.Ok(await service.ChangeRoleAsync(id, AccountId(user), accountId, request.Value.Role, ct)))
            .RequireAuthorization(SpacePolicies.Member);
        members.MapDelete("/{accountId:guid}", async (Guid id, Guid accountId, ClaimsPrincipal user, SpaceService service, CancellationToken ct) =>
        {
            await service.RemoveAsync(id, AccountId(user), accountId, ct);
            return Results.NoContent();
        }).RequireAuthorization(SpacePolicies.Member);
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
