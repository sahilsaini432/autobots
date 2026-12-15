using Autobots.Agent.Routines;
using Autobots.Auth;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Api.Routines;

public sealed record RoutineDto(
    string Id,
    string BotId,
    string Name,
    string Prompt,
    string Cron,
    bool Paused,
    string? ThreadId,
    DateTimeOffset? NextRunAt,
    DateTimeOffset? LastRunAt,
    DateTimeOffset CreatedAt);

public sealed record RoutineRequest(Guid? BotId, string? Name, string? Prompt, string? Cron);

/// <summary>Routines of one account in one space. The routine chat belongs to the account, so other members do not see the routine.</summary>
internal sealed class RoutineService(AutobotsDbContext db)
{
    public const int MaxName = 80;
    public const int MaxPrompt = 20000;
    public const int MaxCron = 100;

    public async Task<List<RoutineDto>> ListAsync(Guid spaceId, Guid accountId, CancellationToken ct)
    {
        var routines = await db.Routines
            .Where(r => r.SpaceId == spaceId && r.AccountId == accountId)
            .OrderBy(r => r.Name).ThenBy(r => r.CreatedAt)
            .ToListAsync(ct);
        return routines.Select(ToDto).ToList();
    }

    public async Task<RoutineDto> CreateAsync(Guid spaceId, Guid accountId, RoutineRequest request, CancellationToken ct)
    {
        var name = request.Name?.Trim();
        var prompt = request.Prompt?.Trim();
        var cron = request.Cron?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > MaxName)
        {
            throw new InvalidRequestException($"A routine needs a name of at most {MaxName} characters.");
        }

        if (string.IsNullOrEmpty(prompt) || prompt.Length > MaxPrompt)
        {
            throw new InvalidRequestException($"A routine needs a task of at most {MaxPrompt} characters.");
        }

        if (cron is null || cron.Length > MaxCron || !RoutineSchedule.TryParse(cron, out _))
        {
            throw new InvalidRequestException("The schedule is not a valid cron expression with five fields.");
        }

        if (request.BotId is not { } botId || !await db.Bots.AnyAsync(b => b.Id == botId && b.SpaceId == spaceId && b.ArchivedAt == null, ct))
        {
            throw new InvalidRequestException("This bot is not in the space.");
        }

        var timeZone = await db.Users.Where(a => a.Id == accountId).Select(a => a.TimeZone).FirstAsync(ct);
        var routine = new Routine
        {
            SpaceId = spaceId,
            AccountId = accountId,
            BotId = botId,
            Name = name,
            Prompt = prompt,
            CronExpression = cron,
            NextRunAt = RoutineSchedule.Next(cron, timeZone, DateTimeOffset.UtcNow),
        };
        db.Routines.Add(routine);
        await db.SaveChangesAsync(ct);
        return ToDto(routine);
    }

    /// <summary>Pausing twice is safe. A paused routine starts no run.</summary>
    public async Task<RoutineDto> PauseAsync(Guid spaceId, Guid accountId, Guid routineId, CancellationToken ct)
    {
        var routine = await FindAsync(spaceId, accountId, routineId, ct);
        routine.PausedAt ??= DateTimeOffset.UtcNow;
        routine.NextRunAt = null;
        await db.SaveChangesAsync(ct);
        return ToDto(routine);
    }

    /// <summary>The next run is the next match from now. Times that passed while the routine was paused do not run.</summary>
    public async Task<RoutineDto> ResumeAsync(Guid spaceId, Guid accountId, Guid routineId, CancellationToken ct)
    {
        var routine = await FindAsync(spaceId, accountId, routineId, ct);
        var timeZone = await db.Users.Where(a => a.Id == accountId).Select(a => a.TimeZone).FirstAsync(ct);
        routine.PausedAt = null;
        routine.NextRunAt = RoutineSchedule.Next(routine.CronExpression, timeZone, DateTimeOffset.UtcNow);
        await db.SaveChangesAsync(ct);
        return ToDto(routine);
    }

    public async Task DeleteAsync(Guid spaceId, Guid accountId, Guid routineId, CancellationToken ct)
    {
        var routine = await FindAsync(spaceId, accountId, routineId, ct);
        db.Routines.Remove(routine);
        await db.SaveChangesAsync(ct);
    }

    private async Task<Routine> FindAsync(Guid spaceId, Guid accountId, Guid routineId, CancellationToken ct) =>
        await db.Routines.FirstOrDefaultAsync(r => r.Id == routineId && r.SpaceId == spaceId && r.AccountId == accountId, ct)
        ?? throw new NotFoundException("This routine does not exist.");

    private static RoutineDto ToDto(Routine r) => new(
        r.Id.ToString(), r.BotId.ToString(), r.Name, r.Prompt, r.CronExpression, r.PausedAt is not null,
        r.ThreadId?.ToString(), r.NextRunAt, r.LastRunAt, r.CreatedAt);
}
