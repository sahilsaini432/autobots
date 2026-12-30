using System.Data.Common;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using Autobots.Agent.Computers;
using Autobots.Agent.Groups;
using Autobots.Agent.Push;
using Autobots.Agent.Tools;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Autobots.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Autobots.Agent;

public enum RunOutcome
{
    /// <summary>Another process holds the run, or the run already ended.</summary>
    Skipped,
    Completed,
    /// <summary>The user stopped the run.</summary>
    Stopped,
    /// <summary>The run failed for good.</summary>
    Failed,
    /// <summary>The run waits for a person to decide on a tool call. No process holds it until the decision.</summary>
    Waiting,
    /// <summary>The attempt failed. The backup job is due now, so a new attempt follows.</summary>
    Retry,
    /// <summary>The process is stopping. The lease is released so another process takes the run.</summary>
    HandedOver,
    /// <summary>Another process took the lease. This process wrote nothing after the loss.</summary>
    LeaseLost,
}

/// <summary>
/// Runs one bot reply. The run starts at once in the process that has it and also runs in a worker after a crash.
/// The executor takes the lease of the run, renews it with heartbeats, and writes only while it still holds the fence.
/// The turn loop streams the model reply into a partial message, so a process that takes over continues from it.
/// </summary>
public sealed partial class RunExecutor(IServiceScopeFactory scopes, IChatClientFactory clients, RunOptions options, ILogger<RunExecutor> logger)
{
    public const string Channel = "autobots_runs";
    public const string LeaseKeyPrefix = "run:";

    private static readonly string Owner = $"{Environment.MachineName}:{Environment.ProcessId}";

    public static string LeaseKey(Guid runId) => $"{LeaseKeyPrefix}{runId:D}";

    /// <summary>Takes the run and drives it to its end. <paramref name="handover"/> asks the executor to hand the run to another process.</summary>
    public async Task<RunOutcome> ExecuteAsync(Guid runId, CancellationToken handover = default)
    {
        long fence;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
            var taken = await new LeaseStore(db).TakeAsync(LeaseKey(runId), options.LeaseTtl, CancellationToken.None);
            if (taken is not { } value)
            {
                return RunOutcome.Skipped;
            }

            fence = value;
        }

        // The run span joins the trace of the request that started the run, so one trace shows the api and the computer.
        using var span = AgentTelemetry.Source.StartActivity("run");
        span?.SetTag("run.id", runId.ToString("D"));
        using var attempt = new Attempt(runId, fence, handover);
        var outcome = await DriveAsync(attempt);
        attempt.Cancel(AttemptReason.Finished);
        await attempt.HeartbeatTask.ConfigureAwait(false);
        if (outcome != RunOutcome.LeaseLost)
        {
            await ReleaseAsync(attempt);
        }

        return outcome;
    }

    private async Task<RunOutcome> DriveAsync(Attempt a)
    {
        try
        {
            if (!await BeginAsync(a))
            {
                return RunOutcome.Skipped;
            }

            a.HeartbeatTask = HeartbeatAsync(a);
            using var main = await OpenMainAsync(a);
            await PrepareToolsAsync(a);
            while (true)
            {
                a.Token.ThrowIfCancellationRequested();
                if (await ResolveCallsAsync(a) == CallsState.Parked)
                {
                    await NotifyAsync(a, approval: true);
                    return RunOutcome.Waiting;
                }

                // A tool call can change the tools, so build the options from the current list.
                var toolOptions = BuildToolOptions(a);
                var context = await LoadContextAsync(a);
                await StreamTurnAsync(a, main.Client, toolOptions, context);
                if (a.Turn.Calls.Count > 0)
                {
                    // The calls run at the top of the loop. Then the model reads the results in the next turn.
                    continue;
                }

                if (await TryCompleteAsync(a, context.LastUserSeq))
                {
                    await NotifyAsync(a, approval: false);
                    await TitleAsync(a, main.Client);
                    return RunOutcome.Completed;
                }
            }
        }
        catch (LeaseLostException)
        {
            return RunOutcome.LeaseLost;
        }
        catch (Exception e) when (a.Reason == AttemptReason.Lost)
        {
            LogLost(logger, a.RunId, e);
            return RunOutcome.LeaseLost;
        }
        catch (Exception) when (a.Reason == AttemptReason.Handover || (a.Reason == AttemptReason.None && a.Handover.IsCancellationRequested))
        {
            return await Safe(a, () => HandOverAsync(a), RunOutcome.LeaseLost);
        }
        catch (RunStoppedException)
        {
            return await StopAsync(a);
        }
        catch (Exception) when (a.Reason == AttemptReason.Stopped)
        {
            return await StopAsync(a);
        }
        catch (PermanentRunException e)
        {
            return await Safe(a, () => FailAsync(a, e.Message, permanent: true), RunOutcome.LeaseLost);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            LogAttemptFailed(logger, a.RunId, e);
            return await Safe(a, () => FailAsync(a, e.Message, permanent: false), RunOutcome.LeaseLost);
        }
    }

    /// <summary>Runs a cleanup write. A lost lease during cleanup is not an error: the new holder owns the run.</summary>
    private static async Task<RunOutcome> Safe(Attempt a, Func<Task<RunOutcome>> write, RunOutcome onLost)
    {
        try
        {
            return await write();
        }
        catch (LeaseLostException)
        {
            return onLost;
        }
        catch (RunStoppedException)
        {
            return RunOutcome.Stopped;
        }
    }

    // ----- start -----

    /// <summary>Marks the run as running. Returns false when the run is gone or ended.</summary>
    private async Task<bool> BeginAsync(Attempt a)
    {
        var ready = false;
        await GuardAsync(a, async db =>
        {
            var run = await db.Runs.FirstOrDefaultAsync(r => r.Id == a.RunId);
            if (run is null)
            {
                return;
            }

            if (!RunStatus.IsActive(run.Status))
            {
                await db.RunJobs.Where(j => j.RunId == a.RunId).ExecuteDeleteAsync();
                return;
            }

            a.SpaceId = run.SpaceId;
            a.BotId = run.BotId;
            a.ThreadId = run.ThreadId;
            a.AccountId = run.AccountId;
            a.GroupId = await db.Threads.Where(t => t.Id == run.ThreadId).Select(t => t.GroupId).FirstOrDefaultAsync();
            a.Checkpoint = (JObject)run.Checkpoint.DeepClone();
            run.Status = RunStatus.Running;
            run.StartedAt ??= DateTimeOffset.UtcNow;
            run.LeaseOwner = Owner;
            run.LeaseFence = a.Fence;
            run.LeaseExpiresAt = DateTimeOffset.UtcNow + options.LeaseTtl;
            run.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
            await new PostgresSignalPublisher(db).PublishAsync(ChatTopics.Thread(run.ThreadId), CancellationToken.None);
            ready = true;
        }, allowStopped: true);
        return ready;
    }

    // ----- heartbeat -----

    private async Task HeartbeatAsync(Attempt a)
    {
        using var timer = new PeriodicTimer(options.HeartbeatInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(a.Stop.Token))
            {
                try
                {
                    await BeatAsync(a);
                }
                catch (Exception e) when (e is NpgsqlException or InvalidOperationException or DbUpdateException)
                {
                    // A database error is not a loss. If it lasts, the lease runs out and the next write ends the attempt.
                    LogHeartbeatFailed(logger, a.RunId, e);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task BeatAsync(Attempt a)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        if (!await new LeaseStore(db).RenewAsync(a.Key, a.Fence, options.LeaseTtl))
        {
            a.Cancel(AttemptReason.Lost);
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var expires = now + options.LeaseTtl;
        var due = now + options.JobDelay;
        await db.RunJobs.Where(j => j.RunId == a.RunId).ExecuteUpdateAsync(s => s.SetProperty(j => j.RunAt, due));
        await db.Runs.Where(r => r.Id == a.RunId).ExecuteUpdateAsync(s => s.SetProperty(r => r.LeaseExpiresAt, expires));
        var status = await db.Runs.Where(r => r.Id == a.RunId).Select(r => r.Status).FirstOrDefaultAsync();
        if (status is null or RunStatus.Cancelled)
        {
            a.Cancel(AttemptReason.Stopped);
        }
    }

    // ----- turn -----

    private sealed record TurnContext(List<ChatMessage> Chat, int LastUserSeq);

    /// <summary>Reads the thread. A partial reply of this run is continued when it is the last message, and closed otherwise.</summary>
    private async Task<TurnContext> LoadContextAsync(Attempt a)
    {
        a.Turn = new Turn();
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var messages = a.GroupId is not null
            ? await LoadGroupMessagesAsync(a)
            : await db.Messages.Where(m => m.ThreadId == a.ThreadId).OrderBy(m => m.Seq).ToListAsync(a.Token);

        var partial = messages.LastOrDefault(m => m.RunId == a.RunId && m.Role == "bot" && IsPartial(m));
        var continueReply = false;
        if (partial is not null && partial.Seq == messages[^1].Seq)
        {
            continueReply = true;
            a.Turn.MessageId = partial.Id;
            a.Turn.Text.Append(TextOf(partial));
        }
        else if (partial is not null)
        {
            await GuardAsync(a, async guarded =>
            {
                var row = await guarded.Messages.FirstAsync(m => m.Id == partial.Id);
                row.Blocks = ClosePartial(row.Blocks);
            });
        }

        a.Turn.ReplyAddress = continueReply ? partial!.ReplyAddress : messages.LastOrDefault(m => m.Role == "user")?.ReplyAddress;

        var bot = await db.Bots.Where(b => b.Id == a.BotId).Select(b => new { b.Name, b.Description, b.Instructions }).FirstOrDefaultAsync(a.Token);
        var name = bot?.Name ?? "";
        var description = bot?.Description ?? "";
        var instructions = bot?.Instructions ?? "";

        var computer = a.Tools.Any(t => t is IComputerTool);
        var parts = new List<string>
        {
            RunPrompts.Platform,
            RunPrompts.Identity(name, description, instructions),
            computer ? RunPrompts.Computer : RunPrompts.NoComputer,
        };
        if (computer)
        {
            var names = await BotSecrets.NamesAsync(db, a.BotId, a.Token);
            if (names.Count > 0)
            {
                parts.Add(RunPrompts.Secrets(names));
            }
        }

        if (a.GroupId is { } groupId)
        {
            if (await GroupDispatch.LoadAsync(db, groupId, a.Token) is { Members.Count: > 0 } roster)
            {
                var others = roster.Members.Where(m => m.Id != a.BotId).Select(m => (m.Name, m.Description)).ToList();
                var lead = roster.Members.FirstOrDefault(m => m.Id == roster.LeadBotId) ?? roster.Members[0];
                parts.Add(RunPrompts.Group(roster.Name, lead.Id == a.BotId ? null : lead.Name, others));
            }
        }

        var intro = string.Join("\n\n", parts);
        var chat = new List<ChatMessage>();
        chat.Add(new ChatMessage(ChatRole.System, intro));

        var facts = await MemoryFacts.NewestAsync(db, a.SpaceId, a.BotId, a.Token);
        if (facts.Count > 0)
        {
            chat.Add(new ChatMessage(ChatRole.System, MemoryPrompts.Recall(facts)));
        }

        if (a.GroupId is not null)
        {
            var authorNames = await AuthorNamesAsync(db, messages, a.BotId, a.Token);
            foreach (var message in messages)
            {
                chat.AddRange(GroupMessages(message, a.BotId, authorNames));
            }
        }
        else
        {
            foreach (var message in messages)
            {
                chat.AddRange(ModelMessages(message));
            }
        }

        if (continueReply)
        {
            chat.Add(new ChatMessage(ChatRole.User, ReplyPrompts.ContinueReply));
        }
        else if (a.GroupId is not null && chat.Count > 0 && chat[^1].Role == ChatRole.Assistant)
        {
            chat.Add(new ChatMessage(ChatRole.User, ReplyPrompts.GroupTurn));
        }

        var lastUserSeq = messages.Where(m => m.Role == "user").Select(m => m.Seq).DefaultIfEmpty(-1).Max();
        return new TurnContext(chat, lastUserSeq);
    }

    /// <summary>Streams one model call into the partial message. It writes at most once for each flush interval.</summary>
    private async Task StreamTurnAsync(Attempt a, IChatClient client, ChatOptions? chatOptions, TurnContext context)
    {
        var turn = a.Turn;
        var lastFlush = Stopwatch.GetTimestamp();
        await foreach (var update in client.GetStreamingResponseAsync(context.Chat, chatOptions, a.Token))
        {
            foreach (var call in update.Contents.OfType<FunctionCallContent>())
            {
                turn.Calls.Add(CallBlock(call));
            }

            if (string.IsNullOrEmpty(update.Text))
            {
                continue;
            }

            turn.Text.Append(update.Text);
            turn.Dirty = true;
            if (Stopwatch.GetElapsedTime(lastFlush) >= options.FlushInterval)
            {
                await FlushAsync(a, final: false);
                lastFlush = Stopwatch.GetTimestamp();
            }
        }

        a.Token.ThrowIfCancellationRequested();
        turn.Dirty |= turn.Calls.Count > 0;
        await FlushAsync(a, final: true);
    }

    /// <summary>Writes the reply so far. A final write also removes the partial mark.</summary>
    private async Task FlushAsync(Attempt a, bool final, bool allowStopped = false)
    {
        var turn = a.Turn;
        if ((turn.Text.Length == 0 && turn.Calls.Count == 0) || (!final && !turn.Dirty))
        {
            return;
        }

        await GuardAsync(a, async db =>
        {
            var created = turn.MessageId is null;
            var blocks = BlocksOf(turn.Text.ToString(), partial: !final, final ? turn.Calls : []);
            if (turn.MessageId is null)
            {
                var seq = (await db.Database
                    .SqlQuery<int>($"UPDATE threads SET next_message_seq = next_message_seq + 1 WHERE id = {a.ThreadId} RETURNING next_message_seq - 1 AS \"Value\"")
                    .ToListAsync()).Single();
                var message = new Message { ThreadId = a.ThreadId, Seq = seq, Role = "bot", Blocks = blocks, BotId = a.BotId, RunId = a.RunId, ReplyAddress = turn.ReplyAddress };
                db.Messages.Add(message);
                turn.MessageId = message.Id;
            }
            else
            {
                (await db.Messages.FirstAsync(m => m.Id == turn.MessageId)).Blocks = blocks;
            }

            await db.SaveChangesAsync();
            var signals = new PostgresSignalPublisher(db);
            await signals.PublishAsync(ChatTopics.Thread(a.ThreadId), CancellationToken.None);
            if (created || final)
            {
                await signals.PublishAsync(ChatTopics.Threads(a.SpaceId, a.AccountId), CancellationToken.None);
            }
        }, allowStopped);
        turn.Dirty = false;
    }

    /// <summary>
    /// Sends a push after the commit that ended the run or parked it for an approval. A failed push does not change the run.
    /// </summary>
    private async Task NotifyAsync(Attempt a, bool approval)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
            var sender = scope.ServiceProvider.GetRequiredService<PushSender>();
            if (approval)
            {
                if (await RunNotifications.ApprovalAsync(db, a.ThreadId, a.RunId, CancellationToken.None) is { } note)
                {
                    await sender.SendAsync(a.AccountId, a.SpaceId, PushKind.Approval, note, CancellationToken.None);
                }
            }
            else if (!a.OtherRunsActive && await RunNotifications.ReplyAsync(db, a.ThreadId, a.RunId, CancellationToken.None) is { } reply)
            {
                await sender.SendAsync(a.AccountId, a.SpaceId, reply.Kind, reply.Note, CancellationToken.None);
            }
        }
        catch (Exception e) when (e is DbException or InvalidOperationException or CryptographicException)
        {
            LogPushFailed(logger, a.RunId, e);
        }
    }

    /// <summary>
    /// Ends the run when no user message is waiting. The check runs under the lock of the run row, and the sender of a
    /// message takes the same lock, so a steering message is never lost. Returns false when a message is waiting.
    /// </summary>
    private async Task<bool> TryCompleteAsync(Attempt a, int lastUserSeq)
    {
        if (a.GroupId is not null)
        {
            return await TryCompleteGroupAsync(a);
        }

        var done = false;
        await GuardAsync(a, async db =>
        {
            await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM runs WHERE id = {a.RunId} FOR UPDATE").ToListAsync();
            if (await db.Messages.AnyAsync(m => m.ThreadId == a.ThreadId && m.Role == "user" && m.Seq > lastUserSeq))
            {
                return;
            }

            var run = await db.Runs.FirstAsync(r => r.Id == a.RunId);
            if (run.Status == RunStatus.Cancelled)
            {
                throw new RunStoppedException();
            }

            var now = DateTimeOffset.UtcNow;
            run.Status = RunStatus.Completed;
            run.CompletedAt = now;
            run.UpdatedAt = now;
            await db.SaveChangesAsync();
            await db.RunJobs.Where(j => j.RunId == a.RunId).ExecuteDeleteAsync();
            var signals = new PostgresSignalPublisher(db);
            await signals.PublishAsync(ChatTopics.Thread(a.ThreadId), CancellationToken.None);
            await signals.PublishAsync(ChatTopics.Threads(a.SpaceId, a.AccountId), CancellationToken.None);
            done = true;
        });
        return done;
    }

    // ----- endings -----

    private async Task<RunOutcome> StopAsync(Attempt a)
    {
        return await Safe(a, async () =>
        {
            await FlushAsync(a, final: true, allowStopped: true);
            return RunOutcome.Stopped;
        }, RunOutcome.LeaseLost);
    }

    /// <summary>
    /// Saves the reply so far and puts the run back in the queue with a job that is due now.
    /// The lease is released after the commit, then a notification tells the other processes.
    /// </summary>
    private async Task<RunOutcome> HandOverAsync(Attempt a)
    {
        await FlushAsync(a, final: false);
        await RequeueAsync(a, error: null, countAttempt: false);
        return RunOutcome.HandedOver;
    }

    private async Task<RunOutcome> FailAsync(Attempt a, string error, bool permanent)
    {
        // A partial reply stays marked, so the next attempt continues it. A final failure closes it.
        await FlushAsync(a, final: permanent);
        var attempts = 0;
        await GuardAsync(a, async db =>
        {
            var job = await db.RunJobs.FirstOrDefaultAsync(j => j.RunId == a.RunId);
            attempts = (job?.Attempts ?? 0) + 1;
            if (permanent || attempts >= options.MaxAttempts)
            {
                var run = await db.Runs.FirstAsync(r => r.Id == a.RunId);
                var now = DateTimeOffset.UtcNow;
                run.Status = RunStatus.Failed;
                run.Error = Truncate(error);
                run.CompletedAt = now;
                run.UpdatedAt = now;
                await db.SaveChangesAsync();
                await db.RunJobs.Where(j => j.RunId == a.RunId).ExecuteDeleteAsync();
                await ClosePartialsAsync(db, a.RunId);
                var signals = new PostgresSignalPublisher(db);
                await signals.PublishAsync(ChatTopics.Thread(a.ThreadId), CancellationToken.None);
                await signals.PublishAsync(ChatTopics.Threads(a.SpaceId, a.AccountId), CancellationToken.None);
            }
        });

        if (permanent || attempts >= options.MaxAttempts)
        {
            return RunOutcome.Failed;
        }

        await RequeueAsync(a, error, countAttempt: true);
        return RunOutcome.Retry;
    }

    /// <summary>Sets the run to queued and the backup job to now. The sweep or a notification starts the next attempt.</summary>
    private async Task RequeueAsync(Attempt a, string? error, bool countAttempt)
    {
        await GuardAsync(a, async db =>
        {
            var now = DateTimeOffset.UtcNow;
            var job = await db.RunJobs.FirstOrDefaultAsync(j => j.RunId == a.RunId);
            if (job is null)
            {
                db.RunJobs.Add(new RunJob { RunId = a.RunId, RunAt = now, Attempts = countAttempt ? 1 : 0 });
            }
            else
            {
                job.RunAt = now;
                job.Attempts += countAttempt ? 1 : 0;
            }

            var run = await db.Runs.FirstAsync(r => r.Id == a.RunId);
            run.Status = RunStatus.Queued;
            run.WakeAt = now;
            run.UpdatedAt = now;
            if (error is not null)
            {
                run.Error = Truncate(error);
            }

            await db.SaveChangesAsync();
            await new PostgresSignalPublisher(db).PublishAsync(ChatTopics.Thread(a.ThreadId), CancellationToken.None);
        });
    }

    /// <summary>Releases the lease at the end of an attempt, so the next holder starts at once.</summary>
    private async Task ReleaseAsync(Attempt a)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
            await new LeaseStore(db).ReleaseAsync(a.Key, a.Fence);
            if (a.Reason == AttemptReason.Handover || a.Handover.IsCancellationRequested)
            {
                // The lease is free now, so the process that gets the notification can take the run.
                await db.Database.ExecuteSqlAsync($"SELECT pg_notify({Channel}, {a.RunId.ToString("D")})");
            }
        }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException or DbUpdateException)
        {
            LogReleaseFailed(logger, a.RunId, e);
        }
    }

    // ----- helpers -----

    /// <summary>
    /// Runs a write in one transaction that first checks the fence. A holder that lost the lease throws
    /// <see cref="LeaseLostException"/> and writes nothing. A stopped run throws <see cref="RunStoppedException"/>.
    /// </summary>
    private async Task GuardAsync(Attempt a, Func<AutobotsDbContext, Task> write, bool allowStopped = false)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        // The database setup retries transient errors, so the whole transaction runs as one unit that can start again.
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync();
            await new LeaseStore(db).AssertHeldAsync(a.Key, a.Fence);
            if (!allowStopped)
            {
                var status = await db.Runs.Where(r => r.Id == a.RunId).Select(r => r.Status).FirstOrDefaultAsync();
                if (status is null or RunStatus.Cancelled)
                {
                    throw new RunStoppedException();
                }
            }

            await write(db);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        });
    }

    private static async Task ClosePartialsAsync(AutobotsDbContext db, Guid runId)
    {
        foreach (var message in (await db.Messages.Where(m => m.RunId == runId).ToListAsync()).Where(IsPartial))
        {
            message.Blocks = ClosePartial(message.Blocks);
        }
    }

    private static string Truncate(string text) => text.Length <= 300 ? text : text[..300];

    private static bool IsPartial(Message m) => m.Blocks.OfType<JObject>().Any(b => (bool?)b["partial"] == true);

    private static string TextOf(Message m) =>
        string.Concat(m.Blocks.OfType<JObject>().Where(b => (string?)b["type"] == "text").Select(b => (string?)b["text"]));

    private static JArray BlocksOf(string text, bool partial, IEnumerable<JObject> calls)
    {
        var blocks = new JArray();
        if (text.Length > 0)
        {
            var block = new JObject { ["type"] = "text", ["text"] = text };
            if (partial)
            {
                block["partial"] = true;
            }

            blocks.Add(block);
        }

        foreach (var call in calls)
        {
            blocks.Add(call.DeepClone());
        }

        return blocks;
    }

    /// <summary>Copies the blocks without the partial mark.</summary>
    private static JArray ClosePartial(JArray blocks)
    {
        var closed = (JArray)blocks.DeepClone();
        foreach (var block in closed.OfType<JObject>())
        {
            block.Remove("partial");
        }

        return closed;
    }

    /// <summary>The text that the model reads for a message. A file is only named, because the model cannot open it.</summary>
    private static string ModelText(Message m)
    {
        var parts = new List<string>();
        foreach (var block in m.Blocks.OfType<JObject>())
        {
            switch ((string?)block["type"])
            {
                case "text":
                    parts.Add((string?)block["text"] ?? "");
                    break;
                case "attachment":
                    parts.Add($"[file: {(string?)block["fileName"]}]");
                    break;
            }
        }

        return string.Join("\n", parts.Where(p => p.Length > 0));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The push for run {RunId} failed.")]
    private static partial void LogPushFailed(ILogger logger, Guid runId, Exception e);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Run {RunId} lost its lease.")]
    private static partial void LogLost(ILogger logger, Guid runId, Exception e);

    [LoggerMessage(Level = LogLevel.Warning, Message = "An attempt of run {RunId} failed.")]
    private static partial void LogAttemptFailed(ILogger logger, Guid runId, Exception e);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The heartbeat of run {RunId} failed. It will try again.")]
    private static partial void LogHeartbeatFailed(ILogger logger, Guid runId, Exception e);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The lease of run {RunId} was not released. It ends when its time runs out.")]
    private static partial void LogReleaseFailed(ILogger logger, Guid runId, Exception e);

    private enum AttemptReason
    {
        None,
        Lost,
        Stopped,
        Handover,
        Finished,
    }

    private sealed class Turn
    {
        public Guid? MessageId { get; set; }
        public string? ReplyAddress { get; set; }
        public StringBuilder Text { get; } = new();
        public List<JObject> Calls { get; } = [];
        public bool Dirty { get; set; }
    }

    /// <summary>The state of one attempt. <see cref="Token"/> ends when the lease is lost, the run is stopped or the process hands over.</summary>
    private sealed class Attempt : IDisposable
    {
        private readonly CancellationTokenSource _cts;
        private int _reason;

        public Attempt(Guid runId, long fence, CancellationToken handover)
        {
            RunId = runId;
            Fence = fence;
            Handover = handover;
            Key = LeaseKey(runId);
            _cts = CancellationTokenSource.CreateLinkedTokenSource(handover);
            Stop = new CancellationTokenSource();
        }

        public Guid RunId { get; }
        public long Fence { get; }
        public string Key { get; }
        public CancellationToken Handover { get; }
        public CancellationToken Token => _cts.Token;

        /// <summary>Ends the heartbeat.</summary>
        public CancellationTokenSource Stop { get; }
        public Task HeartbeatTask { get; set; } = Task.CompletedTask;
        public Turn Turn { get; set; } = new();
        public JObject Checkpoint { get; set; } = new();
        public IReadOnlyList<ITool> Tools { get; set; } = [];

        /// <summary>
        /// The computer-use model of this run, or null when the role has no model or the model is
        /// the main model. The attempt disposes the client.
        /// </summary>
        public ModelClient? ComputerUse { get; set; }

        /// <summary>True when the attempt already tried to open the computer-use model.</summary>
        public bool ComputerUseOpened { get; set; }

        /// <summary>The tools of the nested computer-mode loop: the screen tools and the end of the mode.</summary>
        public IReadOnlyList<ITool> ComputerModeTools { get; set; } = [];

        /// <summary>The calls that the approval model already judged in this attempt.</summary>
        public HashSet<string> Judged { get; } = [];

        public Guid SpaceId { get; set; }
        public Guid BotId { get; set; }
        public Guid ThreadId { get; set; }
        public Guid AccountId { get; set; }
        public Guid? GroupId { get; set; }
        public bool OtherRunsActive { get; set; }

        public AttemptReason Reason => (AttemptReason)Volatile.Read(ref _reason);

        public void Cancel(AttemptReason reason)
        {
            Interlocked.CompareExchange(ref _reason, (int)reason, (int)AttemptReason.None);
            if (reason == AttemptReason.Finished)
            {
                Stop.Cancel();
            }
            else
            {
                _cts.Cancel();
            }
        }

        public void Dispose()
        {
            _cts.Dispose();
            Stop.Dispose();
            ComputerUse?.Dispose();
        }
    }
}
