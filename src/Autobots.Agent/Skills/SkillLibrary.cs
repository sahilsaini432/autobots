using Autobots.Auth;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Agent.Skills;

/// <param name="Added">The names of the skills that the install added.</param>
/// <param name="Skipped">What the install left out, each with the reason, in plain words.</param>
public sealed record SkillInstall(IReadOnlyList<string> Added, IReadOnlyList<string> Skipped);

/// <summary>Adds skills to a space and attaches them to bots.</summary>
public sealed class SkillLibrary(AutobotsDbContext db)
{
    /// <summary>Adds one skill. Throws <see cref="ConflictException"/> when the space has one with this name.</summary>
    public async Task<Skill> AddAsync(Guid spaceId, SkillPackage package, CancellationToken ct)
    {
        var name = package.Name.Trim();
        if (await ExistsAsync(spaceId, name, ct))
        {
            throw new ConflictException("A skill with this name already exists.");
        }

        var skill = NewSkill(spaceId, package);
        db.Skills.Add(skill);
        await db.SaveChangesAsync(ct);
        return skill;
    }

    /// <summary>Adds the skills and attaches them to the bot when botId is set. A skill that exists already is not changed.</summary>
    public async Task<SkillInstall> InstallAsync(Guid spaceId, IEnumerable<SkillPackage> packages, Guid? botId, CancellationToken ct)
    {
        if (botId is { } bot && !await db.Bots.AnyAsync(b => b.Id == bot && b.SpaceId == spaceId && b.ArchivedAt == null, ct))
        {
            throw new NotFoundException("This bot does not exist.");
        }

        var added = new List<string>();
        var skipped = new List<string>();
        foreach (var package in packages)
        {
            var name = package.Name.Trim();
            if (await ExistsAsync(spaceId, name, ct))
            {
                skipped.Add(botId is null
                    ? $"The skill {name} exists already. Delete it first to replace it."
                    : $"The skill {name} is in the library already. Turn it on for this bot, or delete it first to replace it.");
                continue;
            }

            var skill = NewSkill(spaceId, package);
            db.Skills.Add(skill);
            await db.SaveChangesAsync(ct);
            if (botId is { } attached)
            {
                await AttachAsync(attached, skill.Id, ct);
            }

            added.Add(skill.Name);
        }

        return new SkillInstall(added, skipped);
    }

    /// <summary>Attaching twice is safe.</summary>
    public async Task AttachAsync(Guid botId, Guid skillId, CancellationToken ct) =>
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO bot_skills (bot_id, skill_id) VALUES ({botId}, {skillId}) ON CONFLICT DO NOTHING", ct);

    private static Skill NewSkill(Guid spaceId, SkillPackage package) => new()
    {
        SpaceId = spaceId,
        Name = package.Name.Trim(),
        Description = package.Description.Trim(),
        Instructions = package.Instructions.Trim(),
        Files = package.Files,
    };

    private async Task<bool> ExistsAsync(Guid spaceId, string name, CancellationToken ct) =>
        await db.Skills.AnyAsync(s => s.SpaceId == spaceId && EF.Functions.ILike(s.Name, LikePattern.Escape(name)), ct);
}
