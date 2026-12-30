using Autobots.Agent.Computers;
using Autobots.Agent.Tools;
using Autobots.Auth;
using Autobots.Auth.Spaces;
using Autobots.Data.Persistence;
using Autobots.Serialization;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Api.Computers;

public sealed record ComputerProviderDto(string Id, string Name);

/// <summary>The computer setting of a space: the provider of its new computers, the providers the server offers and the images of the provider.</summary>
public sealed record ComputerSettingsDto(string? Provider, IReadOnlyList<ComputerProviderDto> Providers, IReadOnlyList<ComputerImage> Images);

public sealed record ComputerSettingsRequest(string? Provider);

/// <summary>Whether the computer of a bot runs.</summary>
public sealed record ComputerPowerDto(bool Running);

public static class ComputerExtensions
{
    /// <summary>The names that a person sees for the provider ids.</summary>
    private static readonly Dictionary<string, string> Names = new()
    {
        ["docker"] = "Docker",
    };

    /// <summary>Maps the computer routes under <c>/api/spaces/{id}</c>. Members read the setting and start or stop the computer of a bot; admins change the setting and delete computers.</summary>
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
            await EnsureBotAsync(db, id, botId, ct);
            return await computers.DeleteAsync(botId, ct) ? Results.NoContent() : throw new NotFoundException("The bot has no computer of its own.");
        }).RequireAuthorization(SpacePolicies.Admin);

        // A bot without a computer answers with no content, so the page shows no power control.
        group.MapGet("/bots/{botId:guid}/computer", async (Guid id, Guid botId, AutobotsDbContext db, ComputerService computers, CancellationToken ct) =>
        {
            await EnsureBotAsync(db, id, botId, ct);
            return await computers.IsRunningAsync(botId, ct) is { } running ? Reply.Ok(new ComputerPowerDto(running)) : Results.NoContent();
        }).RequireAuthorization(SpacePolicies.Member);

        group.MapPost("/bots/{botId:guid}/computer/start", async (Guid id, Guid botId, AutobotsDbContext db, ComputerService computers, CancellationToken ct) =>
        {
            await EnsureBotAsync(db, id, botId, ct);
            try
            {
                await computers.OpenAsync(botId, ct);
            }
            catch (ToolInputException e)
            {
                throw new InvalidRequestException(e.Message);
            }

            return Reply.Ok(new ComputerPowerDto(true));
        }).RequireAuthorization(SpacePolicies.Member);

        group.MapPost("/bots/{botId:guid}/computer/stop", async (Guid id, Guid botId, AutobotsDbContext db, ComputerService computers, CancellationToken ct) =>
        {
            await EnsureBotAsync(db, id, botId, ct);
            await computers.StopAsync(botId, ct);
            return Reply.Ok(new ComputerPowerDto(false));
        }).RequireAuthorization(SpacePolicies.Member);
        return app;
    }

    private static async Task EnsureBotAsync(AutobotsDbContext db, Guid spaceId, Guid botId, CancellationToken ct)
    {
        if (!await db.Bots.AnyAsync(b => b.Id == botId && b.SpaceId == spaceId, ct))
        {
            throw new NotFoundException("The bot was not found.");
        }
    }

    private static async Task<ComputerSettingsDto> SettingsAsync(Guid spaceId, ComputerService computers, SandboxHost host, CancellationToken ct)
    {
        var providers = host.Providers.Select(p => new ComputerProviderDto(p.Id, Names.GetValueOrDefault(p.Id, p.Id))).ToList();
        if (providers.Count == 0)
        {
            return new ComputerSettingsDto(null, providers, []);
        }

        var provider = await computers.ProviderForSpaceAsync(spaceId, ct);
        return new ComputerSettingsDto(provider.Id, providers, ComputerImages.Named(provider.Images));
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
