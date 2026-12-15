using Autobots.Auth;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Agent;

/// <summary>The database side of a person's decision on a tool call.</summary>
public static class ApprovalDecisions
{
    /// <summary>
    /// Records the decision of the person who owns the chat. When the run waits for this approval, the run goes back to the queue
    /// with a backup job, and the method returns its id. The caller calls <see cref="IRunWaker.Wake"/> with it.
    /// A repeat of the same decision changes nothing. The opposite decision after the first one is a conflict.
    /// </summary>
    public static Task<Guid?> DecideAsync(
        AutobotsDbContext db, ISignalPublisher signals, RunOptions options, Guid spaceId, Guid accountId, Guid approvalId, bool approve, CancellationToken cancellationToken) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(ct => DecideCoreAsync(db, signals, options, spaceId, accountId, approvalId, approve, ct), cancellationToken);

    private static async Task<Guid?> DecideCoreAsync(
        AutobotsDbContext db, ISignalPublisher signals, RunOptions options, Guid spaceId, Guid accountId, Guid approvalId, bool approve, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var run = await (from a in db.Approvals
                         join r in db.Runs on a.RunId equals r.Id
                         where a.Id == approvalId && a.SpaceId == spaceId && r.AccountId == accountId
                         select r).FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException("This approval does not exist.");

        // The executor locks the same row before it waits, so a decision cannot arrive between its check and its wait.
        await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM runs WHERE id = {run.Id} FOR UPDATE").ToListAsync(cancellationToken);
        await db.Entry(run).ReloadAsync(cancellationToken);
        var approval = await db.Approvals.FirstAsync(a => a.Id == approvalId, cancellationToken);
        var status = approve ? "approved" : "denied";
        if (approval.Status != "pending")
        {
            return approval.Status == status ? null : throw new ConflictException("This approval has a decision already.");
        }

        if (!RunStatus.IsActive(run.Status))
        {
            throw new ConflictException("The reply that asked for this approval has ended.");
        }

        var now = DateTimeOffset.UtcNow;
        approval.Status = status;
        approval.DecidedBy = "person";
        approval.DecidedByAccountId = accountId;
        approval.DecidedAt = now;
        Guid? wake = null;
        if (run.Status == RunStatus.Waiting)
        {
            run.Status = RunStatus.Queued;
            run.WakeAt = now;
            run.UpdatedAt = now;
            var job = await db.RunJobs.FirstOrDefaultAsync(j => j.RunId == run.Id, cancellationToken);
            if (job is null)
            {
                db.RunJobs.Add(new RunJob { RunId = run.Id, RunAt = now + options.JobDelay });
            }
            else
            {
                job.RunAt = now + options.JobDelay;
            }

            wake = run.Id;
        }

        await db.SaveChangesAsync(cancellationToken);
        await signals.PublishAsync(ChatTopics.Thread(run.ThreadId), cancellationToken);
        await signals.PublishAsync(ChatTopics.Threads(run.SpaceId, run.AccountId), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return wake;
    }
}
