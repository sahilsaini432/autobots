using Autobots.Agent.Computers;
using Autobots.Agent.Integrations;
using Autobots.Agent.Skills;
using Autobots.Auth;
using Autobots.Auth.Spaces;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Autobots.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json.Linq;

namespace Autobots.Api.Skills;

public sealed record SkillFileDto(string Path, string Content);

public sealed record SkillDto(string Id, string Name, string Description, string Instructions, IReadOnlyList<string> Files, IReadOnlyList<string> BotIds);

public sealed record SkillRequest(string? Name, string? Description, string? Instructions, List<SkillFileDto>? Files);

public sealed record GitHubSkillsRequest(string? Source, Guid? BotId);

public static class SkillExtensions
{
    /// <summary>Maps the skill routes under <c>/api/spaces/{id}</c>. Members of the space add skills and attach them to bots.</summary>
    public static IEndpointRouteBuilder MapSkills(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/spaces/{id:guid}")
            .RequireAuthorization(SpacePolicies.Member)
            .AddEndpointFilter(ClientErrors);

        group.MapGet("/skills", async (Guid id, AutobotsDbContext db, CancellationToken ct) =>
        {
            var skills = await db.Skills.Where(s => s.SpaceId == id).OrderBy(s => s.Name).ToListAsync(ct);
            var ids = skills.Select(s => s.Id).ToList();
            var attached = await db.BotSkills.Where(b => ids.Contains(b.SkillId)).ToListAsync(ct);
            return Reply.Ok(skills.Select(s => new SkillDto(
                s.Id.ToString(), s.Name, s.Description, s.Instructions,
                [.. s.Files.OfType<JObject>().Where(f => (string?)f["path"] != SkillPackage.SkillFileName).Select(f => (string?)f["path"] ?? "")],
                [.. attached.Where(b => b.SkillId == s.Id).Select(b => b.BotId.ToString())])).ToList());
        });

        group.MapPost("/skills", async (Guid id, Body<SkillRequest> request, SkillLibrary library, CancellationToken ct) =>
        {
            var package = SkillPackage.FromFields(
                request.Value.Name,
                request.Value.Description,
                request.Value.Instructions,
                request.Value.Files?.Select(f => new SkillTextFile(f.Path, f.Content)).ToList());
            var skill = await library.AddAsync(id, package, ct);
            return Reply.Created($"/api/spaces/{id}/skills/{skill.Id}", new { id = skill.Id.ToString() });
        });

        group.MapPost("/skills/package", async (Guid id, HttpRequest request, Guid? botId, SkillLibrary library, ComputerService computers, CancellationToken ct) =>
        {
            if (!request.HasFormContentType)
            {
                throw new InvalidRequestException("Choose a zip file.");
            }

            var form = await request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file") ?? throw new InvalidRequestException("Choose a zip file.");
            await using var content = file.OpenReadStream();
            var packages = SkillPackage.ReadZip(content);
            var install = await library.InstallAsync(id, packages, botId, ct);
            if (botId is { } bot)
            {
                await computers.SetupIfRunningAsync(bot, ct);
            }

            return Reply.Ok(new { added = install.Added, skipped = install.Skipped });
        }).DisableAntiforgery().WithMetadata(new RequestSizeLimitAttribute(6_000_000));

        group.MapPost("/skills/github", async (Guid id, Body<GitHubSkillsRequest> request, GitHubImport import, ComputerService computers, CancellationToken ct) =>
        {
            var install = await import.ImportSkillsAsync(id, request.Value.Source, request.Value.BotId, ct);
            if (request.Value.BotId is { } bot)
            {
                await computers.SetupIfRunningAsync(bot, ct);
            }

            return Reply.Ok(new { added = install.Added, skipped = install.Skipped });
        });

        group.MapDelete("/skills/{skillId:guid}", async (Guid id, Guid skillId, AutobotsDbContext db, ComputerService computers, CancellationToken ct) =>
        {
            var botIds = await db.BotSkills.Where(b => b.SkillId == skillId && db.Skills.Any(s => s.Id == skillId && s.SpaceId == id))
                .Select(b => b.BotId).ToListAsync(ct);
            if (await db.Skills.Where(s => s.Id == skillId && s.SpaceId == id).ExecuteDeleteAsync(ct) != 1)
            {
                throw new NotFoundException("The skill was not found.");
            }

            foreach (var botId in botIds)
            {
                await computers.SetupIfRunningAsync(botId, ct);
            }

            return Results.NoContent();
        });

        group.MapPut("/bots/{botId:guid}/skills/{skillId:guid}", async (Guid id, Guid botId, Guid skillId, AutobotsDbContext db, ComputerService computers, CancellationToken ct) =>
        {
            await EnsureInSpaceAsync(db, id, botId, skillId, ct);
            if (!await db.BotSkills.AnyAsync(b => b.BotId == botId && b.SkillId == skillId, ct))
            {
                db.BotSkills.Add(new BotSkill { BotId = botId, SkillId = skillId });
                await db.SaveChangesAsync(ct);
            }

            await computers.SetupIfRunningAsync(botId, ct);
            return Results.NoContent();
        });

        group.MapDelete("/bots/{botId:guid}/skills/{skillId:guid}", async (Guid id, Guid botId, Guid skillId, AutobotsDbContext db, ComputerService computers, CancellationToken ct) =>
        {
            await EnsureInSpaceAsync(db, id, botId, skillId, ct);
            await db.BotSkills.Where(b => b.BotId == botId && b.SkillId == skillId).ExecuteDeleteAsync(ct);
            await computers.SetupIfRunningAsync(botId, ct);
            return Results.NoContent();
        });
        return app;
    }

    private static async Task EnsureInSpaceAsync(AutobotsDbContext db, Guid spaceId, Guid botId, Guid skillId, CancellationToken ct)
    {
        if (!await db.Bots.AnyAsync(b => b.Id == botId && b.SpaceId == spaceId, ct)
            || !await db.Skills.AnyAsync(s => s.Id == skillId && s.SpaceId == spaceId, ct))
        {
            throw new NotFoundException("The bot or the skill was not found.");
        }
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
