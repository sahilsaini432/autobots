using Autobots.Auth;
using Autobots.Auth.Spaces;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Autobots.Serialization;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json.Linq;

namespace Autobots.Api.Skills;

public sealed record SkillFileDto(string Path, string Content);

public sealed record SkillDto(string Id, string Name, string Description, string Instructions, IReadOnlyList<string> Files, IReadOnlyList<string> BotIds);

public sealed record SkillRequest(string? Name, string? Description, string? Instructions, List<SkillFileDto>? Files);

public static class SkillExtensions
{
    public const int MaxName = 80;
    public const int MaxDescription = 500;
    public const int MaxInstructions = 20_000;
    public const int MaxFiles = 20;
    public const int MaxFileChars = 100_000;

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
                [.. s.Files.OfType<JObject>().Select(f => (string?)f["path"] ?? "")],
                [.. attached.Where(b => b.SkillId == s.Id).Select(b => b.BotId.ToString())])).ToList());
        });

        group.MapPost("/skills", async (Guid id, Body<SkillRequest> request, AutobotsDbContext db, CancellationToken ct) =>
        {
            var skill = Validate(id, request.Value);
            if (await db.Skills.AnyAsync(s => s.SpaceId == id && EF.Functions.ILike(s.Name, LikePattern.Escape(skill.Name)), ct))
            {
                throw new ConflictException("A skill with this name already exists.");
            }

            db.Skills.Add(skill);
            await db.SaveChangesAsync(ct);
            return Reply.Created($"/api/spaces/{id}/skills/{skill.Id}", new { id = skill.Id.ToString() });
        });

        group.MapDelete("/skills/{skillId:guid}", async (Guid id, Guid skillId, AutobotsDbContext db, CancellationToken ct) =>
            await db.Skills.Where(s => s.Id == skillId && s.SpaceId == id).ExecuteDeleteAsync(ct) == 1
                ? Results.NoContent()
                : throw new NotFoundException("The skill was not found."));

        group.MapPut("/bots/{botId:guid}/skills/{skillId:guid}", async (Guid id, Guid botId, Guid skillId, AutobotsDbContext db, CancellationToken ct) =>
        {
            await EnsureInSpaceAsync(db, id, botId, skillId, ct);
            if (!await db.BotSkills.AnyAsync(b => b.BotId == botId && b.SkillId == skillId, ct))
            {
                db.BotSkills.Add(new BotSkill { BotId = botId, SkillId = skillId });
                await db.SaveChangesAsync(ct);
            }

            return Results.NoContent();
        });

        group.MapDelete("/bots/{botId:guid}/skills/{skillId:guid}", async (Guid id, Guid botId, Guid skillId, AutobotsDbContext db, CancellationToken ct) =>
        {
            await EnsureInSpaceAsync(db, id, botId, skillId, ct);
            await db.BotSkills.Where(b => b.BotId == botId && b.SkillId == skillId).ExecuteDeleteAsync(ct);
            return Results.NoContent();
        });
        return app;
    }

    internal static Skill Validate(Guid spaceId, SkillRequest request)
    {
        var name = request.Name?.Trim();
        var description = request.Description?.Trim() ?? "";
        var instructions = request.Instructions?.Trim() ?? "";
        if (string.IsNullOrEmpty(name) || name.Length > MaxName)
        {
            throw new InvalidRequestException($"A skill needs a name of at most {MaxName} characters.");
        }

        if (description.Length > MaxDescription)
        {
            throw new InvalidRequestException($"The description can have at most {MaxDescription} characters.");
        }

        if (instructions.Length == 0 || instructions.Length > MaxInstructions)
        {
            throw new InvalidRequestException($"A skill needs instructions of at most {MaxInstructions} characters.");
        }

        var files = request.Files ?? [];
        if (files.Count > MaxFiles || files.Any(f => string.IsNullOrWhiteSpace(f.Path) || (f.Content?.Length ?? 0) > MaxFileChars))
        {
            throw new InvalidRequestException($"A skill can have at most {MaxFiles} files with a name and at most {MaxFileChars} characters each.");
        }

        return new Skill
        {
            SpaceId = spaceId,
            Name = name,
            Description = description,
            Instructions = instructions,
            Files = new JArray(files.Select(f => new JObject { ["path"] = f.Path.Trim(), ["content"] = f.Content ?? "" })),
        };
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
