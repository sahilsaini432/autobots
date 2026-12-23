using Newtonsoft.Json.Linq;
using Autobots.Agent;
using Autobots.Agent.Groups;
using Autobots.Auth;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Autobots.Api.Chats;

public sealed record ThreadDto(string Id, string? BotId, string Preview, DateTimeOffset CreatedAt, DateTimeOffset LastMessageAt, string? Title = null, string? GroupId = null);

public sealed record MessageDto(string Id, string ThreadId, int Seq, string Role, JArray Blocks, string? BotId, string? AuthorAccountId, DateTimeOffset CreatedAt);

public sealed record ThreadRequest(Guid? BotId, Guid? GroupId = null);

/// <param name="Title">The new name. An empty text removes the name.</param>
public sealed record ThreadRenameRequest(string? Title);

/// <param name="ClientNonce">A key that the client picks. A resend with the same key adds no second message.</param>
public sealed record MessageRequest(string? Text, List<Guid>? AttachmentIds, string? ClientNonce);

/// <summary>Threads and messages. A thread belongs to one account, so other members of the space cannot see it.</summary>
internal sealed class ChatService(AutobotsDbContext db, ISignalPublisher signals, AttachmentStore files, RunOptions runOptions, IRunWaker runs)
{
    public const int MaxText = 20000;
    public const int MaxAttachments = 10;
    public const int MaxNonce = 100;
    public const int PreviewLength = 80;
    public const int MaxTitle = 80;

    public async Task<List<ThreadDto>> ListAsync(Guid spaceId, Guid accountId, CancellationToken ct)
    {
        var rows = await db.Threads
            .Where(t => t.SpaceId == spaceId && t.AccountId == accountId)
            .Select(t => new { Thread = t, Last = db.Messages.FirstOrDefault(m => m.ThreadId == t.Id && m.Seq == t.NextMessageSeq - 1) })
            .ToListAsync(ct);
        return rows
            .Select(r => ToDto(r.Thread, r.Last))
            .OrderByDescending(t => t.LastMessageAt)
            .ToList();
    }

    public async Task<ThreadDto> GetAsync(Guid spaceId, Guid accountId, Guid threadId, CancellationToken ct)
    {
        var thread = await FindAsync(spaceId, accountId, threadId, ct);
        var last = await db.Messages.FirstOrDefaultAsync(m => m.ThreadId == threadId && m.Seq == thread.NextMessageSeq - 1, ct);
        return ToDto(thread, last);
    }

    public async Task<ThreadDto> CreateAsync(Guid spaceId, Guid accountId, ThreadRequest request, CancellationToken ct)
    {
        if (request.BotId is not null && request.GroupId is not null)
        {
            throw new InvalidRequestException("Choose a bot or a group, not both.");
        }

        if (request.BotId is { } botId && !await db.Bots.AnyAsync(b => b.Id == botId && b.SpaceId == spaceId && b.ArchivedAt == null, ct))
        {
            throw new InvalidRequestException("This bot is not in the space.");
        }

        if (request.GroupId is { } groupId && !await db.BotGroups.AnyAsync(g => g.Id == groupId && g.SpaceId == spaceId, ct))
        {
            throw new InvalidRequestException("This group is not in the space.");
        }

        var thread = new ChatThread { SpaceId = spaceId, AccountId = accountId, BotId = request.BotId, GroupId = request.GroupId };
        db.Threads.Add(thread);
        await db.SaveChangesAsync(ct);
        await signals.PublishAsync(ChatTopics.Threads(spaceId, accountId), ct);
        return ToDto(thread, null);
    }

    public async Task<ThreadDto> RenameAsync(Guid spaceId, Guid accountId, Guid threadId, ThreadRenameRequest request, CancellationToken ct)
    {
        var title = request.Title?.ReplaceLineEndings(" ").Trim();
        if (title is { Length: > MaxTitle })
        {
            throw new InvalidRequestException($"A name has at most {MaxTitle} characters.");
        }

        var thread = await FindAsync(spaceId, accountId, threadId, ct);
        thread.Title = string.IsNullOrEmpty(title) ? null : title;
        await db.SaveChangesAsync(ct);
        await signals.PublishAsync(ChatTopics.Threads(spaceId, accountId), ct);
        return await GetAsync(spaceId, accountId, threadId, ct);
    }

    public async Task DeleteAsync(Guid spaceId, Guid accountId, Guid threadId, CancellationToken ct)
    {
        var thread = await FindAsync(spaceId, accountId, threadId, ct);
        var keys = await (from a in db.Attachments
                          join m in db.Messages on a.MessageId equals m.Id
                          where m.ThreadId == threadId
                          select a.StorageKey).ToListAsync(ct);
        db.Threads.Remove(thread);
        await db.SaveChangesAsync(ct);
        await files.DeleteQuietlyAsync(keys);
        await signals.PublishAsync(ChatTopics.Thread(threadId), ct);
        await signals.PublishAsync(ChatTopics.Threads(spaceId, accountId), ct);
    }

    /// <summary>Returns the messages with a position above <paramref name="afterSeq"/>, oldest first.</summary>
    public async Task<List<MessageDto>> MessagesAsync(Guid spaceId, Guid accountId, Guid threadId, int afterSeq, CancellationToken ct)
    {
        await FindAsync(spaceId, accountId, threadId, ct);
        var messages = await db.Messages
            .Where(m => m.ThreadId == threadId && m.Seq > afterSeq)
            .OrderBy(m => m.Seq)
            .ToListAsync(ct);
        return messages.Select(ToDto).ToList();
    }

    /// <summary>Adds a message. A repeated <c>ClientNonce</c> returns the first message and sets <c>Created</c> to false.</summary>
    public async Task<(MessageDto Message, bool Created)> SendAsync(Guid spaceId, Guid accountId, Guid threadId, MessageRequest request, CancellationToken ct)
    {
        var thread = await FindAsync(spaceId, accountId, threadId, ct);
        var text = request.Text?.Trim() ?? "";
        var attachmentIds = request.AttachmentIds?.Distinct().ToList() ?? [];
        var nonce = string.IsNullOrWhiteSpace(request.ClientNonce) ? null : request.ClientNonce.Trim();
        if (text.Length == 0 && attachmentIds.Count == 0)
        {
            throw new InvalidRequestException("A message needs text or a file.");
        }

        if (text.Length > MaxText)
        {
            throw new InvalidRequestException($"A message has at most {MaxText} characters.");
        }

        if (attachmentIds.Count > MaxAttachments)
        {
            throw new InvalidRequestException($"A message has at most {MaxAttachments} files.");
        }

        if (nonce is { Length: > MaxNonce })
        {
            throw new InvalidRequestException("The client key is too long.");
        }

        if (nonce is not null && await FindByNonceAsync(threadId, nonce, ct) is { } existing)
        {
            return (ToDto(existing), false);
        }

        var attachments = await db.Attachments
            .Where(a => attachmentIds.Contains(a.Id) && a.SpaceId == spaceId && a.MessageId == null)
            .ToListAsync(ct);
        if (attachments.Count != attachmentIds.Count)
        {
            throw new InvalidRequestException("A file of this message is not available.");
        }

        if (thread.GroupId is { } groupId && (await GroupDispatch.LoadAsync(db, groupId, ct)) is not { Members.Count: > 0 })
        {
            throw new InvalidRequestException("This group has no bots. Add a bot to the group first.");
        }

        var blocks = new JArray();
        if (text.Length > 0)
        {
            blocks.Add(new JObject { ["type"] = "text", ["text"] = text });
        }

        foreach (var a in attachmentIds.Select(id => attachments.First(x => x.Id == id)))
        {
            blocks.Add(new JObject
            {
                ["type"] = "attachment",
                ["id"] = a.Id.ToString(),
                ["fileName"] = a.FileName,
                ["contentType"] = a.ContentType,
                ["sizeBytes"] = a.SizeBytes,
            });
        }

        var newRunIds = new List<Guid>();
        var message = new Message { ThreadId = threadId, Role = "user", Blocks = blocks, AuthorAccountId = accountId, ClientNonce = nonce };
        try
        {
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                var seq = await db.Database
                    .SqlQuery<int>($"UPDATE threads SET next_message_seq = next_message_seq + 1 WHERE id = {threadId} RETURNING next_message_seq - 1 AS \"Value\"")
                    .ToListAsync(ct);
                message.Seq = seq.Single();
                if (db.Entry(message).State == EntityState.Detached)
                {
                    db.Messages.Add(message);
                }

                foreach (var a in attachments)
                {
                    a.MessageId = message.Id;
                }

                await db.SaveChangesAsync(ct);
                // The thread row is locked now. A bot thread gets a run, or its active run takes the message as steering.
                newRunIds = thread.GroupId is not null
                    ? [.. await GroupDispatch.FromPersonAsync(db, thread, text, runOptions, ct)]
                    : await RunDispatch.AttachAsync(db, thread, runOptions, ct) is { } runId ? [runId] : [];
                await transaction.CommitAsync(ct);
            });
        }
        catch (DbUpdateException e) when (nonce is not null && e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Two sends with the same key ran at once. The other one won.
            db.ChangeTracker.Clear();
            return (ToDto(await FindByNonceAsync(threadId, nonce, ct) ?? throw new ConflictException("This message could not be saved. Try again.")), false);
        }

        await signals.PublishAsync(ChatTopics.Thread(threadId), ct);
        await signals.PublishAsync(ChatTopics.Threads(spaceId, accountId), ct);
        foreach (var runId in newRunIds)
        {
            // The run starts here at once. The backup job in the same transaction covers a crash before this line.
            runs.Wake(runId);
        }

        return (ToDto(message), true);
    }

    /// <summary>Stops the active run of the thread. Returns false when no run is active.</summary>
    public async Task<bool> StopRunAsync(Guid spaceId, Guid accountId, Guid threadId, CancellationToken ct) =>
        await RunDispatch.StopAsync(db, signals, await FindAsync(spaceId, accountId, threadId, ct), ct);

    public async Task<RunStateDto> RunStateAsync(Guid spaceId, Guid accountId, Guid threadId, CancellationToken ct)
    {
        await FindAsync(spaceId, accountId, threadId, ct);
        return await RunDispatch.StateAsync(db, threadId, ct);
    }

    private Task<Message?> FindByNonceAsync(Guid threadId, string nonce, CancellationToken ct) =>
        db.Messages.FirstOrDefaultAsync(m => m.ThreadId == threadId && m.ClientNonce == nonce, ct);

    private async Task<ChatThread> FindAsync(Guid spaceId, Guid accountId, Guid threadId, CancellationToken ct) =>
        await db.Threads.FirstOrDefaultAsync(t => t.Id == threadId && t.SpaceId == spaceId && t.AccountId == accountId, ct)
        ?? throw new NotFoundException("This chat does not exist.");

    private static ThreadDto ToDto(ChatThread t, Message? last) =>
        new(t.Id.ToString(), t.BotId?.ToString(), last is null ? "" : Preview(last), t.CreatedAt, last?.CreatedAt ?? t.CreatedAt, t.Title, t.GroupId?.ToString());

    private static string Preview(Message message)
    {
        var text = message.Blocks.OfType<JObject>().FirstOrDefault(b => (string?)b["type"] == "text")?["text"]?.Value<string>();
        text ??= message.Blocks.OfType<JObject>().FirstOrDefault()?["fileName"]?.Value<string>() ?? "";
        text = text.ReplaceLineEndings(" ");
        return text.Length <= PreviewLength ? text : text[..PreviewLength] + "...";
    }

    private static MessageDto ToDto(Message m) =>
        new(m.Id.ToString(), m.ThreadId.ToString(), m.Seq, m.Role, m.Blocks, m.BotId?.ToString(), m.AuthorAccountId?.ToString(), m.CreatedAt);
}
