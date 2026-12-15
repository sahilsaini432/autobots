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
public sealed record RunStateDto(string Status, string? Error);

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

        var now = DateTimeOffset.UtcNow;
        var run = new Run { SpaceId = thread.SpaceId, BotId = botId, ThreadId = thread.Id, AccountId = thread.AccountId, WakeAt = now };
        db.Runs.Add(run);
        db.RunJobs.Add(new RunJob { RunId = run.Id, RunAt = now + options.JobDelay });
        await db.SaveChangesAsync(cancellationToken);
        return run.Id;
    }

    /// <summary>Stops the active run of a thread. The holder sees the new status at its next write or heartbeat. Returns false when no run is active.</summary>
    public static Task<bool> StopAsync(AutobotsDbContext db, ISignalPublisher signals, ChatThread thread, CancellationToken cancellationToken) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(ct => StopCoreAsync(db, signals, thread, ct), cancellationToken);

    private static async Task<bool> StopCoreAsync(AutobotsDbContext db, ISignalPublisher signals, ChatThread thread, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var ids = await db.Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM runs WHERE thread_id = {thread.Id} AND status IN ('queued', 'running', 'waiting') FOR UPDATE")
            .ToListAsync(cancellationToken);
        if (ids.Count == 0)
        {
            return false;
        }

        var now = DateTimeOffset.UtcNow;
        await db.Runs.Where(r => ids.Contains(r.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, RunStatus.Cancelled).SetProperty(r => r.CompletedAt, now).SetProperty(r => r.UpdatedAt, now), cancellationToken);
        await db.RunJobs.Where(j => ids.Contains(j.RunId)).ExecuteDeleteAsync(cancellationToken);
        await signals.PublishAsync(ChatTopics.Thread(thread.Id), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>The state of the newest run of a thread.</summary>
    public static async Task<RunStateDto> StateAsync(AutobotsDbContext db, Guid threadId, CancellationToken cancellationToken)
    {
        var run = await db.Runs.Where(r => r.ThreadId == threadId)
            .OrderByDescending(r => r.CreatedAt)
            .Select(r => new { r.Status, r.Error })
            .FirstOrDefaultAsync(cancellationToken);
        return run is null ? new RunStateDto("idle", null) : new RunStateDto(run.Status, run.Error);
    }
}
