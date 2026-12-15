using System.Security.Claims;
using Autobots.Auth;
using Autobots.Auth.Spaces;
using Autobots.Serialization;

namespace Autobots.Api.Routines;

public static class RoutineExtensions
{
    public static IServiceCollection AddRoutines(this IServiceCollection services) => services.AddScoped<RoutineService>();

    /// <summary>Maps the routine routes under <c>/api/spaces/{id}/routines</c>. A member sees and changes only the routines of its own account.</summary>
    public static IEndpointRouteBuilder MapRoutines(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/spaces/{id:guid}/routines")
            .RequireAuthorization(SpacePolicies.Member)
            .AddEndpointFilter(ClientErrors);
        group.MapGet("/", async (Guid id, ClaimsPrincipal user, RoutineService service, CancellationToken ct) =>
            Reply.Ok(await service.ListAsync(id, AccountId(user), ct)));
        group.MapPost("/", async (Guid id, Body<RoutineRequest> request, ClaimsPrincipal user, RoutineService service, CancellationToken ct) =>
        {
            var routine = await service.CreateAsync(id, AccountId(user), request, ct);
            return Reply.Created($"/api/spaces/{id}/routines/{routine.Id}", routine);
        });
        group.MapPost("/{routineId:guid}/pause", async (Guid id, Guid routineId, ClaimsPrincipal user, RoutineService service, CancellationToken ct) =>
            Reply.Ok(await service.PauseAsync(id, AccountId(user), routineId, ct)));
        group.MapPost("/{routineId:guid}/resume", async (Guid id, Guid routineId, ClaimsPrincipal user, RoutineService service, CancellationToken ct) =>
            Reply.Ok(await service.ResumeAsync(id, AccountId(user), routineId, ct)));
        group.MapDelete("/{routineId:guid}", async (Guid id, Guid routineId, ClaimsPrincipal user, RoutineService service, CancellationToken ct) =>
        {
            await service.DeleteAsync(id, AccountId(user), routineId, ct);
            return Results.NoContent();
        });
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
