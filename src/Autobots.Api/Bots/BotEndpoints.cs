using Autobots.Serialization;
using Autobots.Auth;
using Autobots.Auth.Spaces;

namespace Autobots.Api.Bots;

public static class BotExtensions
{
    public static IServiceCollection AddBots(this IServiceCollection services) => services.AddScoped<BotService>().AddScoped<BotSecretService>();

    /// <summary>Maps the bot routes under <c>/api/spaces/{id}/bots</c>. Only members of the space may use them.</summary>
    public static IEndpointRouteBuilder MapBots(this IEndpointRouteBuilder app)
    {
        var bots = app.MapGroup("/api/spaces/{id:guid}/bots")
            .RequireAuthorization(SpacePolicies.Member)
            .AddEndpointFilter(ClientErrors);
        bots.MapGet("/", async (Guid id, BotService service, CancellationToken ct) =>
            Reply.Ok(await service.ListAsync(id, ct)));
        bots.MapPost("/", async (Guid id, Body<BotRequest> request, BotService service, CancellationToken ct) =>
        {
            var bot = await service.CreateAsync(id, request, ct);
            return Reply.Created($"/api/spaces/{id}/bots/{bot.Id}", bot);
        });
        bots.MapGet("/{botId:guid}", async (Guid id, Guid botId, BotService service, CancellationToken ct) =>
            Reply.Ok(await service.GetAsync(id, botId, ct)));
        bots.MapPut("/{botId:guid}", async (Guid id, Guid botId, Body<BotRequest> request, BotService service, CancellationToken ct) =>
            Reply.Ok(await service.UpdateAsync(id, botId, request, ct)));
        bots.MapGet("/{botId:guid}/secrets", async (Guid id, Guid botId, BotSecretService service, CancellationToken ct) =>
            Reply.Ok(await service.ListAsync(id, botId, ct)));
        bots.MapPut("/{botId:guid}/secrets/{name}", async (Guid id, Guid botId, string name, Body<BotSecretRequest> request, BotSecretService service, CancellationToken ct) =>
            Reply.Ok(await service.SetAsync(id, botId, name, request, ct)));
        bots.MapDelete("/{botId:guid}/secrets/{name}", async (Guid id, Guid botId, string name, BotSecretService service, CancellationToken ct) =>
        {
            await service.DeleteAsync(id, botId, name, ct);
            return Results.NoContent();
        });
        // A delete removes the chats of every member, so only an admin may do it.
        bots.MapDelete("/{botId:guid}", async (Guid id, Guid botId, BotService service, CancellationToken ct) =>
        {
            await service.DeleteAsync(id, botId, ct);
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
