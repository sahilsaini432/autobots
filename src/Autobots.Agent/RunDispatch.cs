using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Agent;

public static class RunStatus
{
    public const string Queued = "queued";
    public const string Running = "running";
    public const string Completed = "completed";
    public const string Failed = "failed";
    public const string Cancelled = "cancelled";
    public const string Waiting = "waiting";

    public static bool IsActive(string status) => status is Queued or Running or Waiting;
}

/// <param name="Status">One of <c>idle</c>, <c>queued</c>, <c>running</c>, <c>waiting</c>, <c>completed</c>, <c>failed</c>, <c>cancelled</c>.</param>
public sealed record RunStateDto(string Status, string? Error, IReadOnlyList<RunBotDto>? Bots = null);

public sealed record RunBotDto(string BotId, string Status, string? Error);

/// <summary>The database side of a run: make it due, stop it, read its state. Each call takes the caller's context.</summary>
public static class RunDispatch
{
    /// <summary>
    /// Makes a run due for a message that was just added to <paramref name="thread"/>. Call it inside the transaction
    /// of the message, after the thread row was locked. When a run is active, the run takes the message as steering
    /// and this method returns null. Otherwise it adds the run and its backup job and returns the run id.
    /// The caller calls <see cref="IRunWaker.Wake"/> after the commit.
    /// </summary>
    public static async Task<Guid?> AttachAsync(AutobotsDbContext db, ChatThread thread, RunOptions options, CancellationToken cancellationToken)
    {
        if (thread.BotId is not { } botId)
        {
            return null;
        }

        // The lock makes a steering message and the end of the run exclude each other.
        var active = await db.Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM runs WHERE thread_id = {thread.Id} AND status IN ('queued', 'running', 'waiting') FOR UPDATE")
            .ToListAsync(cancellationToken);
        if (active.Count > 0)
        {
            return null;
        }

        return await AddRunAsync(db, thread, botId, "message", [], options, cancellationToken);
    }

    /// <summary>
    /// Makes a run due for one bot in a group chat. Call it inside the transaction of the caller, after the thread
    /// row was locked. When the bot has an active run in the thread, it gets no second run: the run is nudged and
    /// <paramref name="askerBotId"/> is added to its <c>AskedBy</c>. Otherwise the new run takes over the
    /// <c>AskedBy</c> entries that stayed on ended runs of this bot in the thread and returns the run id.
    /// The caller calls <see cref="IRunWaker.Wake"/> after the commit.
    /// </summary>
    public static async Task<Guid?> AttachAsync(AutobotsDbContext db, ChatThread thread, Guid botId, Guid? askerBotId, string trigger, RunOptions options, CancellationToken cancellationToken)
    {
        var activeIds = await db.Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM runs WHERE thread_id = {thread.Id} AND bot_id = {botId} AND status IN ('queued', 'running', 'waiting') FOR UPDATE")
            .ToListAsync(cancellationToken);
        if (activeIds.Count > 0)
        {
            var activeRuns = await db.Runs.Where(r => activeIds.Contains(r.Id)).ToListAsync(cancellationToken);
            foreach (var run in activeRuns)
            {
                run.Nudged = true;
                if (askerBotId is { } asker && !run.AskedBy.Contains(asker))
                {
                    run.AskedBy.Add(asker);
                }
            }

            await db.SaveChangesAsync(cancellationToken);
            return null;
        }

        var inherited = new List<Guid>();
        var oldRuns = await db.Runs
            .Where(r => r.ThreadId == thread.Id && r.BotId == botId
                && r.Status != RunStatus.Queued && r.Status != RunStatus.Running && r.Status != RunStatus.Waiting)
            .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id)
            .ToListAsync(cancellationToken);
        foreach (var oldRun in oldRuns)
        {
            foreach (var askedBy in oldRun.AskedBy)
            {
                if (!inherited.Contains(askedBy))
                {
                    inherited.Add(askedBy);
                }
            }

            oldRun.AskedBy = [];
        }

        var askedByList = new List<Guid>();
        if (askerBotId is { } askerId)
        {
            askedByList.Add(askerId);
        }

        foreach (var askedBy in inherited)
        {
            if (!askedByList.Contains(askedBy))
            {
                askedByList.Add(askedBy);
            }
        }

        return await AddRunAsync(db, thread, botId, trigger, askedByList, options, cancellationToken);
    }

    private static async Task<Guid> AddRunAsync(AutobotsDbContext db, ChatThread thread, Guid botId, string trigger, IReadOnlyList<Guid> askedBy, RunOptions options, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var run = new Run { SpaceId = thread.SpaceId, BotId = botId, ThreadId = thread.Id, AccountId = thread.AccountId, WakeAt = now, Trigger = trigger, AskedBy = [.. askedBy] };
        db.Runs.Add(run);
        db.RunJobs.Add(new RunJob { RunId = run.Id, RunAt = now + options.JobDelay });
        await db.SaveChangesAsync(cancellationToken);
        return run.Id;
    }

    /// <summary>Stops the active runs of a thread and clears <c>AskedBy</c> on all runs of the thread. Returns false when no run is active.</summary>
    public static Task<bool> StopAsync(AutobotsDbContext db, ISignalPublisher signals, ChatThread thread, CancellationToken cancellationToken) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(ct => StopCoreAsync(db, signals, thread, ct), cancellationToken);

    private static async Task<bool> StopCoreAsync(AutobotsDbContext db, ISignalPublisher signals, ChatThread thread, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // The lock order is always the thread row, then the run rows. Two runs that end at once would deadlock otherwise.
        await db.Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM threads WHERE id = {thread.Id} FOR UPDATE")
            .ToListAsync(cancellationToken);
        var ids = await db.Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM runs WHERE thread_id = {thread.Id} AND status IN ('queued', 'running', 'waiting') ORDER BY id FOR UPDATE")
            .ToListAsync(cancellationToken);
        if (ids.Count > 0)
        {
            var now = DateTimeOffset.UtcNow;
            await db.Runs.Where(r => ids.Contains(r.Id))
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, RunStatus.Cancelled).SetProperty(r => r.CompletedAt, now).SetProperty(r => r.UpdatedAt, now), cancellationToken);
            await db.RunJobs.Where(j => ids.Contains(j.RunId)).ExecuteDeleteAsync(cancellationToken);
        }

        var runs = await db.Runs.Where(r => r.ThreadId == thread.Id).ToListAsync(cancellationToken);
        var changed = false;
        foreach (var run in runs)
        {
            if (run.AskedBy.Count > 0)
            {
                run.AskedBy = [];
                changed = true;
            }
        }

        if (changed)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        if (ids.Count == 0)
        {
            await transaction.CommitAsync(cancellationToken);
            return false;
        }

        await signals.PublishAsync(ChatTopics.Thread(thread.Id), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>The state of the newest run of a thread. A group chat also lists the newest run of each bot.</summary>
    public static async Task<RunStateDto> StateAsync(AutobotsDbContext db, Guid threadId, CancellationToken cancellationToken)
    {
        var groupId = await db.Threads.Where(t => t.Id == threadId).Select(t => t.GroupId).FirstOrDefaultAsync(cancellationToken);
        if (groupId is null)
        {
            var run = await db.Runs.Where(r => r.ThreadId == threadId)
                .OrderByDescending(r => r.CreatedAt)
                .Select(r => new { r.Status, r.Error })
                .FirstOrDefaultAsync(cancellationToken);
            return run is null ? new RunStateDto("idle", null) : new RunStateDto(run.Status, run.Error);
        }

        var runs = await db.Runs.Where(r => r.ThreadId == threadId)
            .OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id)
            .Select(r => new { r.BotId, r.Status, r.Error })
            .ToListAsync(cancellationToken);
        if (runs.Count == 0)
        {
            return new RunStateDto("idle", null, []);
        }

        var status = runs.Any(r => r.Status is RunStatus.Queued or RunStatus.Running) ? "running"
            : runs.Any(r => r.Status == RunStatus.Waiting) ? "waiting"
            : runs[0].Status;
        var bots = runs.GroupBy(r => r.BotId)
            .Select(g => g.First())
            .Where(r => RunStatus.IsActive(r.Status) || r.Status == RunStatus.Failed)
            .Select(r => new RunBotDto(r.BotId.ToString(), r.Status, r.Error))
            .ToList();
        return new RunStateDto(status, runs[0].Error, bots);
    }
}
