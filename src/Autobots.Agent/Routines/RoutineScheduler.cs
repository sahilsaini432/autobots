using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;
using Npgsql;

namespace Autobots.Agent.Routines;

/// <summary>
/// Starts a run for each routine that is due. It sleeps until the next due time, so a routine starts on time.
/// A routine whose chat has an active run waits: it stays due and the next pass tries it again.
/// A routine fires at most once for each pass, so a long wait does not cause a burst of runs.
/// </summary>
public sealed partial class RoutineScheduler(IServiceScopeFactory scopes, IRunWaker runs, RunOptions options, ILogger<RoutineScheduler> logger) : BackgroundService
{
    private static readonly TimeSpan MinSleep = TimeSpan.FromMilliseconds(250);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var sleep = options.SweepInterval;
                try
                {
                    await FireDueAsync(stoppingToken);
                    sleep = await SleepTimeAsync(stoppingToken);
                }
                catch (Exception e) when (e is NpgsqlException or InvalidOperationException or DbUpdateException)
                {
                    LogFailed(logger, e);
                }

                await Task.Delay(sleep, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Starts a run for each due routine and returns their ids. A routine in a busy chat is not in the list.</summary>
    public async Task<IReadOnlyList<Guid>> FireDueAsync(CancellationToken cancellationToken)
    {
        var fired = new List<Guid>();
        var skipped = new List<Guid>();
        while (true)
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
            var signals = scope.ServiceProvider.GetRequiredService<ISignalPublisher>();
            Guid? runId = null;
            Guid? routineId = null;
            var finished = false;
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                runId = null;
                routineId = null;
                finished = false;
                await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
                // SKIP LOCKED lets two workers share the due routines without firing one twice.
                var routine = (await db.Routines
                    .FromSql($"""
                        SELECT * FROM routines
                        WHERE paused_at IS NULL AND next_run_at <= clock_timestamp() AND id <> ALL({skipped.ToArray()})
                        ORDER BY next_run_at LIMIT 1 FOR UPDATE SKIP LOCKED
                        """)
                    .ToListAsync(cancellationToken)).FirstOrDefault();
                if (routine is null)
                {
                    finished = true;
                    return;
                }

                routineId = routine.Id;
                runId = await FireAsync(db, signals, routine, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            });

            if (finished)
            {
                return fired;
            }

            if (runId is { } id)
            {
                // The run starts here at once. The backup job in the same transaction covers a crash before this line.
                runs.Wake(id);
                fired.Add(routineId!.Value);
            }
            else
            {
                skipped.Add(routineId!.Value);
            }
        }
    }

    /// <summary>Adds the prompt as a message in the routine chat and makes the run. Returns null when the chat is busy.</summary>
    private async Task<Guid?> FireAsync(AutobotsDbContext db, ISignalPublisher signals, Routine routine, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var account = await db.Users.AsNoTracking().FirstAsync(a => a.Id == routine.AccountId, cancellationToken);
        var botActive = await db.Bots.AnyAsync(b => b.Id == routine.BotId && b.ArchivedAt == null, cancellationToken);
        if (!botActive)
        {
            // A routine of an archived bot never runs. The owner can still delete it.
            routine.PausedAt = now;
            routine.NextRunAt = null;
            await db.SaveChangesAsync(cancellationToken);
            return null;
        }

        var thread = routine.ThreadId is { } threadId
            ? await db.Threads.AsNoTracking().FirstOrDefaultAsync(t => t.Id == threadId, cancellationToken)
            : null;
        if (thread is null)
        {
            thread = new ChatThread { SpaceId = routine.SpaceId, AccountId = routine.AccountId, BotId = routine.BotId };
            db.Threads.Add(thread);
            routine.ThreadId = thread.Id;
            await db.SaveChangesAsync(cancellationToken);
        }

        // The thread lock is the first lock, as in a user message. Then a new run cannot start between the check and the message.
        await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM threads WHERE id = {thread.Id} FOR UPDATE").ToListAsync(cancellationToken);
        var busy = await db.Runs.AnyAsync(r => r.ThreadId == thread.Id && (r.Status == RunStatus.Queued || r.Status == RunStatus.Running || r.Status == "waiting"), cancellationToken);
        if (busy)
        {
            return null;
        }

        var seq = (await db.Database
            .SqlQuery<int>($"UPDATE threads SET next_message_seq = next_message_seq + 1 WHERE id = {thread.Id} RETURNING next_message_seq - 1 AS \"Value\"")
            .ToListAsync(cancellationToken)).Single();
        db.Messages.Add(new Message
        {
            ThreadId = thread.Id,
            Seq = seq,
            Role = "user",
            Blocks = new JArray { new JObject { ["type"] = "text", ["text"] = routine.Prompt } },
            AuthorAccountId = routine.AccountId,
        });
        await db.SaveChangesAsync(cancellationToken);

        var runId = await RunDispatch.AttachAsync(db, thread, options, cancellationToken)
            ?? throw new InvalidOperationException("The chat had no active run, but the run was not made.");
        await db.Runs.Where(r => r.Id == runId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Trigger, "routine").SetProperty(r => r.RoutineId, routine.Id), cancellationToken);

        routine.LastRunAt = now;
        routine.NextRunAt = RoutineSchedule.Next(routine.CronExpression, account.TimeZone, now);
        await db.SaveChangesAsync(cancellationToken);
        await signals.PublishAsync(ChatTopics.Thread(thread.Id), cancellationToken);
        await signals.PublishAsync(ChatTopics.Threads(routine.SpaceId, routine.AccountId), cancellationToken);
        return runId;
    }

    /// <summary>The time until the next routine is due. It never exceeds the sweep interval, so a new routine is found.</summary>
    private async Task<TimeSpan> SleepTimeAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var next = await db.Routines.Where(r => r.PausedAt == null && r.NextRunAt != null)
            .MinAsync(r => r.NextRunAt, cancellationToken);
        if (next is null)
        {
            return options.SweepInterval;
        }

        var wait = next.Value - DateTimeOffset.UtcNow;
        return wait > options.SweepInterval ? options.SweepInterval : wait < MinSleep ? MinSleep : wait;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The routine pass failed. It will run again.")]
    private static partial void LogFailed(ILogger logger, Exception e);
}
