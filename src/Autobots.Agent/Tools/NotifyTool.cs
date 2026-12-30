using System.Security.Cryptography;
using System.Text;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;
using Npgsql;

namespace Autobots.Agent.Tools;

public sealed class NotifyToolSource(IServiceScopeFactory scopes) : IBotToolSource
{
    public async Task<IReadOnlyList<ITool>> ToolsAsync(Guid botId, bool forRun, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var connected = await (from c in db.MessagingConversations
                               join connection in db.MessagingConnections on c.ConnectionId equals connection.Id
                               where connection.BotId == botId && c.IsDirect && c.NotificationsEnabled
                               select c.Id).AnyAsync(cancellationToken);
        // The registry has bot scope; the call checks the account and space as well.
        return connected ? [new NotifyTool()] : [];
    }
}

public sealed class NotifyTool : ITool
{
    public ToolDefinition Definition => NotifyDefinition.Value;
    public bool IsAvailable => true;

    public async Task<ToolOutput> RunAsync(JObject arguments, ToolContext context, CancellationToken cancellationToken)
    {
        var text = ((string?)arguments["message"])?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > 20000)
        {
            throw new ToolInputException("Give a message of 1 to 20000 characters.");
        }

        if (context.RunId == Guid.Empty || string.IsNullOrEmpty(context.CallId))
        {
            throw new ToolInputException("Notifications must be sent from a run.");
        }

        var db = context.Services.GetRequiredService<AutobotsDbContext>();
        var nonce = $"notify:{context.RunId:D}:{context.CallId}";
        var messageId = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(nonce))[..16]);
        Guid? threadId = null;
        try
        {
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
                if (await ExistingAsync(db, messageId, context, cancellationToken) is { } sent)
                {
                    threadId = sent;
                    await transaction.CommitAsync(cancellationToken);
                    return;
                }

                var destination = await (from c in db.MessagingConversations
                                         join connection in db.MessagingConnections on c.ConnectionId equals connection.Id
                                         join t in db.Threads on c.ThreadId equals t.Id
                                         where connection.BotId == context.BotId && connection.SpaceId == context.SpaceId
                                             && connection.AccountId == context.AccountId && t.AccountId == context.AccountId
                                             && c.IsDirect && c.NotificationsEnabled
                                         orderby c.CreatedAt descending, c.Id
                                         select c).FirstOrDefaultAsync(cancellationToken)
                    ?? throw new ToolInputException("Choose a direct chat for notifications in this bot's messaging settings first.");
                threadId = destination.ThreadId;
                var seq = (await db.Database.SqlQuery<int>($"""
                    UPDATE threads SET next_message_seq = next_message_seq + 1
                    WHERE id = {threadId.Value} RETURNING next_message_seq - 1 AS "Value"
                    """).ToListAsync(cancellationToken)).Single();
                db.Messages.Add(new Message
                {
                    Id = messageId,
                    ThreadId = threadId.Value,
                    Seq = seq,
                    Role = "bot",
                    BotId = context.BotId,
                    ClientNonce = nonce,
                    Blocks = [new JObject { ["type"] = "text", ["text"] = text }],
                });
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            });
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            threadId = await ExistingAsync(db, messageId, context, cancellationToken);
            if (threadId is null)
            {
                throw;
            }
        }
        var signals = new PostgresSignalPublisher(db);
        await signals.PublishAsync(ChatTopics.Thread(threadId!.Value), cancellationToken);
        await signals.PublishAsync(ChatTopics.Threads(context.SpaceId, context.AccountId), cancellationToken);
        return "Sent the notification to the selected direct chat.";
    }

    private static Task<Guid?> ExistingAsync(AutobotsDbContext db, Guid messageId, ToolContext context, CancellationToken ct) =>
        (from m in db.Messages
         join t in db.Threads on m.ThreadId equals t.Id
         where m.Id == messageId && m.BotId == context.BotId && t.SpaceId == context.SpaceId && t.AccountId == context.AccountId
         select (Guid?)m.ThreadId).FirstOrDefaultAsync(ct);
}
