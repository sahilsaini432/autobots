using Newtonsoft.Json.Linq;

namespace Autobots.Data.Entities;

public sealed class ChatThread
{
    public Guid Id { get; set; } = Ids.New();
    public Guid SpaceId { get; set; }
    public Guid? BotId { get; set; }
    /// <summary>A group chat has a group and no bot.</summary>
    public Guid? GroupId { get; set; }
    public Guid AccountId { get; set; }
    /// <summary>A name that the person chose. Null means the chat shows the start of its last message.</summary>
    public string? Title { get; set; }
    public int NextMessageSeq { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class Message
{
    public Guid Id { get; set; } = Ids.New();
    public Guid ThreadId { get; set; }
    /// <summary>Position in the thread. Unique per thread.</summary>
    public int Seq { get; set; }
    /// <summary>One of <c>user</c>, <c>bot</c>, <c>system</c>.</summary>
    public required string Role { get; set; }
    public JArray Blocks { get; set; } = new();
    public Guid? BotId { get; set; }
    public Guid? AuthorAccountId { get; set; }
    public Guid? RunId { get; set; }
    /// <summary>Client-chosen key that makes a resend idempotent.</summary>
    public string? ClientNonce { get; set; }
    /// <summary>The external reply target captured for this message, rather than a newer conversation event.</summary>
    public string? ReplyAddress { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class Attachment
{
    public Guid Id { get; set; } = Ids.New();
    public Guid SpaceId { get; set; }
    public Guid? MessageId { get; set; }
    public required string FileName { get; set; }
    public required string ContentType { get; set; }
    public long SizeBytes { get; set; }
    public required string StorageKey { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class Run
{
    public Guid Id { get; set; } = Ids.New();
    public Guid SpaceId { get; set; }
    public Guid BotId { get; set; }
    public Guid ThreadId { get; set; }
    public Guid AccountId { get; set; }
    /// <summary>One of <c>queued</c>, <c>running</c>, <c>waiting</c>, <c>completed</c>, <c>failed</c>, <c>cancelled</c>.</summary>
    public string Status { get; set; } = "queued";
    /// <summary>What started the run: <c>message</c>, <c>routine</c> or <c>handoff</c>.</summary>
    public string Trigger { get; set; } = "message";
    public string? ModelId { get; set; }
    public string? Error { get; set; }
    public string? LeaseOwner { get; set; }
    public long LeaseFence { get; set; }
    public DateTimeOffset? LeaseExpiresAt { get; set; }
    public DateTimeOffset? WakeAt { get; set; }
    public Guid? RoutineId { get; set; }
    /// <summary>New work arrived for this run while it was active. The run does one more turn before it ends. Only group chats use it.</summary>
    public bool Nudged { get; set; }
    /// <summary>The bots that tagged this bot and still wait for its answer. Only group chats use it.</summary>
    public List<Guid> AskedBy { get; set; } = [];
    public string? ClientNonce { get; set; }
    /// <summary>
    /// The models that the run uses, by role: <c>{ "main": { "connectionId": "...", "modelId": "..." }, "approval": ... }</c>.
    /// A run that waits for a person keeps the same models after it resumes, even if the role settings change.
    /// </summary>
    public JObject Checkpoint { get; set; } = new();
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// The durable backup of a run. The row is written in the same transaction that makes the run due, and deleted when the run ends.
/// When <see cref="RunAt"/> passes, a worker starts the run again, so a lost start or a failed attempt does not lose the run.
/// </summary>
public sealed class RunJob
{
    public Guid RunId { get; set; }
    public DateTimeOffset RunAt { get; set; }
    /// <summary>The number of attempts that failed cleanly.</summary>
    public int Attempts { get; set; }
}

public sealed class Approval
{
    public Guid Id { get; set; } = Ids.New();
    public Guid SpaceId { get; set; }
    public Guid RunId { get; set; }
    public required string ToolName { get; set; }
    public JObject Arguments { get; set; } = new();
    /// <summary>The id of the tool call in the message block that this approval decides.</summary>
    public string CallId { get; set; } = "";
    /// <summary>One of <c>pending</c>, <c>approved</c>, <c>denied</c>.</summary>
    public string Status { get; set; } = "pending";
    /// <summary>Who decided: <c>person</c> or <c>model</c>. Null while the approval is pending.</summary>
    public string? DecidedBy { get; set; }
    public Guid? DecidedByAccountId { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class Routine
{
    public Guid Id { get; set; } = Ids.New();
    public Guid SpaceId { get; set; }
    public Guid BotId { get; set; }
    /// <summary>The account that made the routine. Its time zone sets the cron times, and the routine chat is its chat.</summary>
    public Guid AccountId { get; set; }
    /// <summary>The chat where the routine runs. The scheduler makes it on the first run, and again if the account deletes it.</summary>
    public Guid? ThreadId { get; set; }
    public required string Name { get; set; }
    public required string Prompt { get; set; }
    public required string CronExpression { get; set; }
    public DateTimeOffset? PausedAt { get; set; }
    public DateTimeOffset? NextRunAt { get; set; }
    public DateTimeOffset? LastRunAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
