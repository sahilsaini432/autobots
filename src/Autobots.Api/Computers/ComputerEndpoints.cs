using Autobots.Agent.Computers;
using Autobots.Auth;
using Autobots.Auth.Spaces;
using Autobots.Data.Persistence;
using Autobots.Serialization;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Api.Computers;

public sealed record ComputerProviderDto(string Id, string Name);

/// <summary>The computer setting of a space: the provider of its new computers and the providers the server offers.</summary>
public sealed record ComputerSettingsDto(string? Provider, IReadOnlyList<ComputerProviderDto> Providers);

public sealed record ComputerSettingsRequest(string? Provider);

public static class ComputerExtensions
{
    /// <summary>The names that a person sees for the provider ids.</summary>
    private static readonly Dictionary<string, string> Names = new()
    {
        ["docker"] = "Docker",
        ["kubernetes"] = "Kubernetes",
    };

    /// <summary>Maps the computer routes under <c>/api/spaces/{id}</c>. Members read the setting; admins change it and delete computers.</summary>
    public static IEndpointRouteBuilder MapComputers(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/spaces/{id:guid}").AddEndpointFilter(ClientErrors);

        group.MapGet("/computers/settings", async (Guid id, ComputerService computers, SandboxHost host, CancellationToken ct) =>
            Reply.Ok(await SettingsAsync(id, computers, host, ct)))
            .RequireAuthorization(SpacePolicies.Member);

        group.MapPut("/computers/settings", async (Guid id, Body<ComputerSettingsRequest> request, AutobotsDbContext db, ComputerService computers, SandboxHost host, CancellationToken ct) =>
        {
            var wanted = request.Value.Provider?.Trim().ToLowerInvariant();
            if (host.Find(wanted) is null)
            {
                throw new InvalidRequestException("This server does not offer this computer provider.");
            }

            await db.Spaces.Where(s => s.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.ComputerProvider, wanted), ct);
            return Reply.Ok(await SettingsAsync(id, computers, host, ct));
        }).RequireAuthorization(SpacePolicies.Admin);

        group.MapDelete("/bots/{botId:guid}/computer", async (Guid id, Guid botId, AutobotsDbContext db, ComputerService computers, CancellationToken ct) =>
        {
            if (!await db.Bots.AnyAsync(b => b.Id == botId && b.SpaceId == id, ct))
            {
                throw new NotFoundException("The bot was not found.");
            }

            return await computers.DeleteAsync(botId, ct) ? Results.NoContent() : throw new NotFoundException("The bot has no computer of its own.");
        }).RequireAuthorization(SpacePolicies.Admin);
        return app;
    }

    private static async Task<ComputerSettingsDto> SettingsAsync(Guid spaceId, ComputerService computers, SandboxHost host, CancellationToken ct)
    {
        var providers = host.Providers.Select(p => new ComputerProviderDto(p.Id, Names.GetValueOrDefault(p.Id, p.Id))).ToList();
        return providers.Count == 0
            ? new ComputerSettingsDto(null, providers)
            : new ComputerSettingsDto((await computers.ProviderForSpaceAsync(spaceId, ct)).Id, providers);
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
