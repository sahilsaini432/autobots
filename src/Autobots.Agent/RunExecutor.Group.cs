using Autobots.Agent.Computers;
using Autobots.Agent.Groups;
using Autobots.Agent.Tools;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace Autobots.Agent;

/// <summary>Group chats: the context of a run and the end of a run.</summary>
public sealed partial class RunExecutor
{
    /// <summary>
    /// Reads the thread for a group chat. The clear of <c>nudged</c> and the read of the messages
    /// run in one guarded transaction that locks the thread row first, so a message is in the
    /// context exactly when its nudge is cleared.
    /// </summary>
    private async Task<TurnContext> LoadGroupContextAsync(Attempt a)
    {
        a.Turn = new Turn();
        List<Message> messages = [];
        await GuardAsync(a, async db =>
        {
            await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM threads WHERE id = {a.ThreadId} FOR UPDATE").ToListAsync();
            await db.Runs.Where(r => r.Id == a.RunId).ExecuteUpdateAsync(s => s.SetProperty(r => r.Nudged, false));
            messages = await db.Messages.Where(m => m.ThreadId == a.ThreadId).OrderBy(m => m.Seq).ToListAsync();
        });

        var continueReply = false;
        var partial = messages.LastOrDefault(m => m.RunId == a.RunId && m.Role == "bot" && IsPartial(m));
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

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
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

        var authorNames = await AuthorNamesAsync(db, messages, a.BotId, a.Token);
        foreach (var message in messages)
        {
            chat.AddRange(GroupMessages(message, a.BotId, authorNames));
        }

        if (continueReply)
        {
            chat.Add(new ChatMessage(ChatRole.User, ReplyPrompts.ContinueReply));
        }
        else if (chat.Count > 0 && chat[^1].Role == ChatRole.Assistant)
        {
            chat.Add(new ChatMessage(ChatRole.User, ReplyPrompts.GroupTurn));
        }

        var lastUserSeq = messages.Where(m => m.Role == "user").Select(m => m.Seq).DefaultIfEmpty(-1).Max();
        return new TurnContext(chat, lastUserSeq);
    }

    /// <summary>The names of the bot authors of the messages, by bot id. A missing bot has no name.</summary>
    private static async Task<Dictionary<Guid, string>> AuthorNamesAsync(AutobotsDbContext db, IReadOnlyList<Message> messages, Guid botId, CancellationToken cancellationToken)
    {
        var ids = messages.Where(m => m.Role == "bot" && m.BotId is { } id && id != botId).Select(m => m.BotId!.Value).Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        return await db.Bots.Where(b => ids.Contains(b.Id)).Select(b => new { b.Id, b.Name }).ToDictionaryAsync(b => b.Id, b => b.Name, cancellationToken);
    }

    /// <summary>
    /// The model view of one message in a group chat. Own messages keep their tool calls and results.
    /// Other messages become one user message with the name of the author in brackets.
    /// </summary>
    private static IEnumerable<ChatMessage> GroupMessages(Message message, Guid botId, Dictionary<Guid, string> authorNames)
    {
        if (message.BotId == botId)
        {
            return ModelMessages(message);
        }

        if (message.Role == "system" || IsPartial(message))
        {
            return [];
        }

        var text = ModelText(message);
        if (text.Length == 0)
        {
            return [];
        }

        var author = message.Role == "user" ? "Person" : authorNames.TryGetValue(message.BotId ?? Guid.Empty, out var name) ? name : "Deleted bot";
        return [new ChatMessage(ChatRole.User, $"[{author}]\n{text}")];
    }

    /// <summary>
    /// Ends a group run when no nudge is set. The thread row locks first, then the run row.
    /// A nudge makes the loop do one more turn. On completion, the tags of all messages of the
    /// run start other bots, and each new run is woken after the commit.
    /// </summary>
    private async Task<bool> TryCompleteGroupAsync(Attempt a)
    {
        var done = false;
        IReadOnlyList<Guid> newRunIds = [];
        await GuardAsync(a, async db =>
        {
            done = false;
            newRunIds = [];
            a.OtherRunsActive = false;
            await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM threads WHERE id = {a.ThreadId} FOR UPDATE").ToListAsync();
            await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM runs WHERE id = {a.RunId} FOR UPDATE").ToListAsync();
            var run = await db.Runs.FirstAsync(r => r.Id == a.RunId);
            if (run.Status == RunStatus.Cancelled)
            {
                throw new RunStoppedException();
            }

            if (run.Nudged)
            {
                return;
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

            var thread = await db.Threads.SingleAsync(t => t.Id == a.ThreadId);
            var runMessages = await db.Messages
                .Where(m => m.ThreadId == a.ThreadId && m.Role == "bot" && m.RunId == a.RunId)
                .OrderBy(m => m.Seq)
                .ToListAsync();
            var text = string.Join("\n", runMessages.Select(ModelText));
            newRunIds = await GroupDispatch.FromCompletionAsync(db, thread, run, text, options, CancellationToken.None);
            a.OtherRunsActive = await db.Runs.AnyAsync(r => r.ThreadId == a.ThreadId && r.Id != a.RunId
                && (r.Status == RunStatus.Queued || r.Status == RunStatus.Running || r.Status == RunStatus.Waiting));
            done = true;
        });

        if (!done)
        {
            return false;
        }

        await using var scope = scopes.CreateAsyncScope();
        var waker = scope.ServiceProvider.GetRequiredService<IRunWaker>();
        foreach (var runId in newRunIds)
        {
            waker.Wake(runId);
        }

        return true;
    }
}
