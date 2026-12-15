using System.Security.Claims;
using Autobots.Auth;
using Autobots.Auth.Spaces;
using Autobots.Serialization;

namespace Autobots.Api.Tools;

public static class ToolExtensions
{
    public static IServiceCollection AddToolSettings(this IServiceCollection services) => services.AddScoped<ToolService>();

    /// <summary>Maps the tool routes of a bot and the approval routes under <c>/api/spaces/{id}</c>. Only members of the space may use them.</summary>
    public static IEndpointRouteBuilder MapTools(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/spaces/{id:guid}")
            .RequireAuthorization(SpacePolicies.Member)
            .AddEndpointFilter(ClientErrors);

        group.MapGet("/bots/{botId:guid}/tools", async (Guid id, Guid botId, ToolService service, CancellationToken ct) =>
            Reply.Ok(await service.ListAsync(id, botId, ct)));
        group.MapPut("/bots/{botId:guid}/tools/{name}", async (Guid id, Guid botId, string name, Body<ToolSettingRequest> request, ToolService service, CancellationToken ct) =>
            Reply.Ok(await service.SetAsync(id, botId, name, request, ct)));

        group.MapPost("/approvals/{approvalId:guid}/approve", async (Guid id, Guid approvalId, ClaimsPrincipal user, ToolService service, CancellationToken ct) =>
            Reply.Ok(await service.DecideAsync(id, AccountId(user), approvalId, approve: true, ct)));
        group.MapPost("/approvals/{approvalId:guid}/deny", async (Guid id, Guid approvalId, ClaimsPrincipal user, ToolService service, CancellationToken ct) =>
            Reply.Ok(await service.DecideAsync(id, AccountId(user), approvalId, approve: false, ct)));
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
