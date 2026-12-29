using System.Security.Claims;
using Autobots.Auth;
using Autobots.Auth.Spaces;
using Autobots.Serialization;

namespace Autobots.Api.Groups;

public static class GroupExtensions
{
    public static IServiceCollection AddGroups(this IServiceCollection services) => services.AddScoped<GroupService>();

    /// <summary>Maps the group routes under <c>/api/spaces/{id}/groups</c>. Only members of the space may use them.</summary>
    public static IEndpointRouteBuilder MapGroups(this IEndpointRouteBuilder app)
    {
        var groups = app.MapGroup("/api/spaces/{id:guid}/groups")
            .RequireAuthorization(SpacePolicies.Member)
            .AddEndpointFilter(ClientErrors);
        groups.MapGet("/", async (Guid id, GroupService service, CancellationToken ct) =>
            Reply.Ok(await service.ListAsync(id, ct)));
        groups.MapPost("/", async (Guid id, Body<GroupRequest> request, GroupService service, CancellationToken ct) =>
        {
            var group = await service.CreateAsync(id, request, ct);
            return Reply.Created($"/api/spaces/{id}/groups/{group.Id}", group);
        });
        groups.MapGet("/{groupId:guid}", async (Guid id, Guid groupId, GroupService service, CancellationToken ct) =>
            Reply.Ok(await service.GetAsync(id, groupId, ct)));
        groups.MapPut("/{groupId:guid}", async (Guid id, Guid groupId, Body<GroupRequest> request, GroupService service, CancellationToken ct) =>
            Reply.Ok(await service.UpdateAsync(id, groupId, request, ct)));
        // A delete removes the chats of every member, so only an admin may do it.
        groups.MapDelete("/{groupId:guid}", async (Guid id, Guid groupId, GroupService service, CancellationToken ct) =>
        {
            await service.DeleteAsync(id, groupId, ct);
            return Results.NoContent();
        }).RequireAuthorization(SpacePolicies.Admin);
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
