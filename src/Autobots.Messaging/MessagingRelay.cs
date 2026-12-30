using System.Text;
using Autobots.Agent;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;
using Npgsql;

namespace Autobots.Messaging;

/// <summary>
/// Moves messages between a messaging app and the chat threads. An inbound message becomes a user message of a thread and starts a run
/// in this process at once. A finished bot message goes back to the app. The thread is the source of truth, so the app is only a view of it.
/// </summary>
public sealed class MessagingRelay(IServiceScopeFactory scopes, RunOptions runOptions, IRunWaker runs)
{
    public const int MaxText = 20000;
    public const int MaxNonce = 100;

    /// <summary>Adds the message to the thread of its conversation and makes a run due. A repeated message is ignored.</summary>
    public async Task ReceiveAsync(Guid connectionId, InboundMessage message, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var connection = await db.MessagingConnections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == connectionId, cancellationToken);
        if (connection is null || !await db.Bots.AnyAsync(b => b.Id == connection.BotId && b.ArchivedAt == null, cancellationToken))
        {
            return;
        }

        var text = Compose(message);
        if (text.Length == 0)
        {
            return;
        }

        var thread = await FindOrCreateThreadAsync(db, connection, message.ConversationId, cancellationToken);
        var nonce = $"{connection.Provider}:{message.MessageId}";
        if (nonce.Length > MaxNonce || await db.Messages.AnyAsync(m => m.ThreadId == thread.Id && m.ClientNonce == nonce, cancellationToken))
        {
            return;
        }

        var user = new Message
        {
            ThreadId = thread.Id,
            Role = "user",
            Blocks = [new JObject { ["type"] = "text", ["text"] = text }],
            AuthorAccountId = connection.AccountId,
            ClientNonce = nonce,
            ReplyAddress = message.ReplyAddress,
        };
        Guid? newRunId = null;
        try
        {
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
                var seq = await db.Database
                    .SqlQuery<int>($"UPDATE threads SET next_message_seq = next_message_seq + 1 WHERE id = {thread.Id} RETURNING next_message_seq - 1 AS \"Value\"")
                    .ToListAsync(cancellationToken);
                user.Seq = seq.Single();
                await SaveConversationAsync(db, connection.Id, message, cancellationToken);
                if (db.Entry(user).State == EntityState.Detached)
                {
                    db.Messages.Add(user);
                }

                await db.SaveChangesAsync(cancellationToken);
                newRunId = await RunDispatch.AttachAsync(db, thread, runOptions, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            });
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // The app sent the same message twice at once. The other call won.
            return;
        }

        var signals = new PostgresSignalPublisher(db);
        await signals.PublishAsync(ChatTopics.Thread(thread.Id), cancellationToken);
        await signals.PublishAsync(ChatTopics.Threads(thread.SpaceId, thread.AccountId), cancellationToken);
        if (newRunId is { } runId)
        {
            // The backup job of the run covers a crash before this line.
            runs.Wake(runId);
        }
    }

    /// <summary>
    /// Sends every finished bot message that the app did not get yet. A message that is still streaming (<c>partial</c>) waits.
    /// A crash between the send and the save of the position sends the message again, so delivery is at least once.
    /// It also sends one notice for a newest run that waits for approval or failed for good.
    /// A failure in one conversation does not stop the others. It throws an <see cref="AggregateException"/> after all conversations finish.
    /// </summary>
    public async Task DeliverAsync(Guid connectionId, IMessagingSession session, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var pending = await (from c in db.MessagingConversations
                             join t in db.Threads on c.ThreadId equals t.Id
                             where c.ConnectionId == connectionId && t.NextMessageSeq - 1 > c.DeliveredSeq
                             select new { c.Id, c.ExternalId, c.ReplyAddress, c.ThreadId, c.DeliveredSeq })
            .ToListAsync(cancellationToken);
        var failures = new List<Exception>();
        foreach (var conversation in pending)
        {
            await CollectAsync(async () =>
            {
                var messages = await db.Messages
                    .Where(m => m.ThreadId == conversation.ThreadId && m.Seq > conversation.DeliveredSeq)
                    .OrderBy(m => m.Seq)
                    .ToListAsync(cancellationToken);
                foreach (var message in messages)
                {
                    if (message.Role == "bot")
                    {
                        if (IsPartial(message))
                        {
                            break;
                        }

                        if (TextOf(message) is { Length: > 0 } text)
                        {
                            await session.SendAsync(conversation.ExternalId, message.ReplyAddress ?? conversation.ReplyAddress, text, cancellationToken);
                        }
                    }

                    var seq = message.Seq;
                    await db.MessagingConversations.Where(c => c.Id == conversation.Id && c.DeliveredSeq < seq)
                        .ExecuteUpdateAsync(s => s.SetProperty(c => c.DeliveredSeq, seq), cancellationToken);
                }
            }, failures);
        }

        await DeliverNoticesAsync(db, connectionId, session, failures, cancellationToken);
        if (failures.Count > 0)
        {
            throw new AggregateException(failures);
        }
    }

    private static async Task CollectAsync(Func<Task> work, List<Exception> failures)
    {
        try
        {
            await work();
        }
        catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException)
        {
            failures.Add(e);
        }
    }

    private static async Task DeliverNoticesAsync(AutobotsDbContext db, Guid connectionId, IMessagingSession session, List<Exception> failures, CancellationToken cancellationToken)
    {
        var notices = await (from c in db.MessagingConversations
                             where c.ConnectionId == connectionId
                             let newest = db.Runs.Where(r => r.ThreadId == c.ThreadId)
                                 .OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id)
                                 .FirstOrDefault()
                             where newest != null && newest.UpdatedAt > c.NoticedAt
                                   && (newest.Status == RunStatus.Waiting || newest.Status == RunStatus.Failed)
                             select new { Conversation = c, Run = newest! })
            .ToListAsync(cancellationToken);
        // The text never names the error or tool arguments. It gives no link or approval action: a shared conversation shares one account, so approval stays in Autobots.
        foreach (var notice in notices)
        {
            await CollectAsync(async () =>
            {
                string text;
                if (notice.Run.Status == RunStatus.Waiting)
                {
                    var tools = await db.Approvals
                        .Where(a => a.RunId == notice.Run.Id && a.Status == "pending")
                        .OrderBy(a => a.CreatedAt)
                        .Select(a => a.ToolName)
                        .ToListAsync(cancellationToken);
                    var names = tools.Distinct().ToList();
                    if (names.Count == 0)
                    {
                        return;
                    }

                    text = $"I need your approval to use {string.Join(", ", names.Select(name => $"`{name}`"))}. Open Autobots to decide.";
                }
                else
                {
                    text = "I could not finish the reply. Open Autobots to see the error.";
                }

                await session.SendAsync(notice.Conversation.ExternalId, notice.Conversation.ReplyAddress, text, cancellationToken);
                await db.MessagingConversations
                    .Where(c => c.Id == notice.Conversation.Id && c.NoticedAt < notice.Run.UpdatedAt)
                    .ExecuteUpdateAsync(s => s.SetProperty(c => c.NoticedAt, notice.Run.UpdatedAt), cancellationToken);
            }, failures);
        }
    }

    private static async Task SaveConversationAsync(AutobotsDbContext db, Guid connectionId, InboundMessage message, CancellationToken cancellationToken)
    {
        await db.MessagingConversations.Where(c => c.ConnectionId == connectionId && c.ExternalId == message.ConversationId)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.IsDirect, message.IsDirect)
                .SetProperty(c => c.DirectName, message.IsDirect ? message.AuthorName : null), cancellationToken);
        if (message.ReplyAddress is { } address)
        {
            await db.MessagingConversations
                .Where(c => c.ConnectionId == connectionId && c.ExternalId == message.ConversationId && c.ReplyAddress != address)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.ReplyAddress, address), cancellationToken);
        }
    }

    private static async Task<ChatThread> FindOrCreateThreadAsync(AutobotsDbContext db, MessagingConnection connection, string externalId, CancellationToken cancellationToken)
    {
        var existing = await FindThreadAsync(db, connection.Id, externalId, cancellationToken);
        if (existing is not null)
        {
            return existing;
        }

        var thread = new ChatThread { SpaceId = connection.SpaceId, BotId = connection.BotId, AccountId = connection.AccountId };
        db.Threads.Add(thread);
        db.MessagingConversations.Add(new MessagingConversation { ConnectionId = connection.Id, ExternalId = externalId, ThreadId = thread.Id });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return thread;
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            return await FindThreadAsync(db, connection.Id, externalId, cancellationToken) ?? throw new InvalidOperationException("The conversation vanished.");
        }
    }

    private static Task<ChatThread?> FindThreadAsync(AutobotsDbContext db, Guid connectionId, string externalId, CancellationToken cancellationToken) =>
        (from c in db.MessagingConversations
         join t in db.Threads on c.ThreadId equals t.Id
         where c.ConnectionId == connectionId && c.ExternalId == externalId
         select t).FirstOrDefaultAsync(cancellationToken);

    /// <summary>The text of the user message. A shared conversation names the sender. A file is named in the text, because the app keeps the file.</summary>
    private static string Compose(InboundMessage message)
    {
        var text = new StringBuilder(message.Text.Trim());
        foreach (var file in message.Files)
        {
            text.Append(text.Length > 0 ? "\n" : "").Append($"[File: {file.Name} ({file.ContentType}, {file.SizeBytes} bytes) {file.Url}]");
        }

        var result = text.ToString();
        if (result.Length > MaxText)
        {
            result = result[..MaxText];
        }

        return message.IsDirect || result.Length == 0 ? result : $"{message.AuthorName}: {result}";
    }

    private static bool IsPartial(Message message) =>
        message.Blocks.OfType<JObject>().Any(b => b["partial"]?.Value<bool>() == true);

    private static string TextOf(Message message) =>
        string.Join("\n", message.Blocks.OfType<JObject>().Where(b => (string?)b["type"] == "text").Select(b => (string?)b["text"] ?? "")).Trim();
}
