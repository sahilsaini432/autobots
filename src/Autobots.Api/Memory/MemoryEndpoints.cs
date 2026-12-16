using Autobots.Agent.Tools;
using Autobots.Auth;
using Autobots.Auth.Spaces;
using Autobots.Data.Persistence;
using Autobots.Serialization;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Api.Memory;

/// <param name="BotId">Null for a shared fact of the space.</param>
public sealed record MemoryFactDto(string Id, string? BotId, string Content, DateTimeOffset CreatedAt);

public sealed record MemoryFactRequest(string? Content, Guid? BotId);

public static class MemoryExtensions
{
    /// <summary>
    /// Maps the memory routes under <c>/api/spaces/{id}/memory</c>. Members of the space read, add and delete the facts
    /// of the space and of its bots, as they use the bots in chats.
    /// </summary>
    public static IEndpointRouteBuilder MapMemory(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/spaces/{id:guid}/memory")
            .RequireAuthorization(SpacePolicies.Member)
            .AddEndpointFilter(ClientErrors);

        group.MapGet("/", async (Guid id, AutobotsDbContext db, CancellationToken ct) =>
        {
            var facts = await db.MemoryEntries.Where(m => m.SpaceId == id).OrderByDescending(m => m.CreatedAt).ToListAsync(ct);
            return Reply.Ok(facts.Select(m => new MemoryFactDto(m.Id.ToString(), m.BotId?.ToString(), m.Content, m.CreatedAt)).ToList());
        });

        group.MapPost("/", async (Guid id, Body<MemoryFactRequest> request, AutobotsDbContext db, CancellationToken ct) =>
        {
            string fact;
            try
            {
                fact = MemoryFacts.Validate(request.Value.Content);
            }
            catch (ToolInputException e)
            {
                throw new InvalidRequestException(e.Message);
            }

            if (request.Value.BotId is { } botId && !await db.Bots.AnyAsync(b => b.Id == botId && b.SpaceId == id, ct))
            {
                throw new NotFoundException("The bot was not found.");
            }

            await MemoryFacts.SaveAsync(db, id, request.Value.BotId, fact, ct);
            return Results.NoContent();
        });

        group.MapDelete("/{factId:guid}", async (Guid id, Guid factId, AutobotsDbContext db, CancellationToken ct) =>
            await db.MemoryEntries.Where(m => m.Id == factId && m.SpaceId == id).ExecuteDeleteAsync(ct) == 1
                ? Results.NoContent()
                : throw new NotFoundException("The fact was not found."));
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
