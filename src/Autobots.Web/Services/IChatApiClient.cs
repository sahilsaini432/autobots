namespace Autobots.Web.Services;

/// <param name="Title">The name that the person gave the chat, or null.</param>
/// <param name="GroupId">The group of a group chat, or null.</param>
public sealed record ThreadInfo(Guid Id, Guid? BotId, string Preview, DateTimeOffset LastMessageAt, string? Title = null, Guid? GroupId = null)
{
    /// <summary>What the lists show: the name, or else the start of the last message.</summary>
    public string Label => string.IsNullOrWhiteSpace(Title) ? Preview : Title;
}

/// <param name="Type">"text", "attachment" or "tool_call".</param>
/// <param name="CallName">For a tool call: the name of the tool.</param>
/// <param name="CallStatus">For a tool call: <c>pending</c>, <c>awaiting</c>, <c>done</c>, <c>denied</c> or <c>error</c>.</param>
/// <param name="CallArguments">For a tool call: the arguments as short text.</param>
/// <param name="CallResult">For a tool call: the result text. Empty until the call ends.</param>
/// <param name="ApprovalId">For a tool call that waits for a person: the approval to decide.</param>
/// <param name="CallArgumentsJson">For a tool call: the arguments as raw JSON text. Empty when no arguments.</param>
public sealed record BlockInfo(
    string Type, string Text, Guid? AttachmentId, string FileName, long SizeBytes,
    string CallName = "", string CallStatus = "", string CallArguments = "", string CallResult = "", Guid? ApprovalId = null, string CallArgumentsJson = "");

/// <param name="Role">"user", "bot" or "system".</param>
/// <param name="BotId">The bot that wrote the message, or null for a person.</param>
public sealed record MessageInfo(Guid Id, int Seq, string Role, IReadOnlyList<BlockInfo> Blocks, DateTimeOffset CreatedAt, Guid? BotId = null);

/// <summary>A file that a person picked in the composer.</summary>
public sealed record UploadFile(string FileName, string ContentType, Stream Content);

/// <summary>The outcome of a chat call. <see cref="Missing"/> is true when the thread or the access is gone.</summary>
public sealed record ChatResult(bool Succeeded, string? Error, ThreadInfo? Thread = null, bool Missing = false);

/// <summary>A downloaded attachment. The caller disposes <see cref="Content"/>.</summary>
public sealed record AttachmentFile(string FileName, string ContentType, Stream Content);

/// <param name="Status">One of <c>idle</c>, <c>queued</c>, <c>running</c>, <c>completed</c>, <c>failed</c>, <c>cancelled</c>.</param>
/// <param name="Bots">The newest run of each bot in a group chat, or null for a chat with one bot.</param>
public sealed record RunInfo(string Status, string? Error, IReadOnlyList<RunBotInfo>? Bots = null)
{
    public static RunInfo Idle { get; } = new("idle", null);

    public bool Active => Status is "queued" or "running" or "waiting";
}

/// <param name="Status">One of <c>idle</c>, <c>queued</c>, <c>running</c>, <c>waiting</c>, <c>completed</c>, <c>failed</c>, <c>cancelled</c>.</param>
public sealed record RunBotInfo(Guid BotId, string Status, string? Error);

/// <summary>The web reaches the chat API only through this interface, so tests can use a fake.</summary>
public interface IChatApiClient
{
    /// <summary>Returns the threads of the signed-in account in a space. Returns an empty list when the API cannot answer.</summary>
    Task<IReadOnlyList<ThreadInfo>> ListThreadsAsync(Guid spaceId, CancellationToken cancellationToken);

    Task<ChatResult> CreateThreadAsync(Guid spaceId, Guid? botId, Guid? groupId, CancellationToken cancellationToken);

    Task<ChatResult> GetThreadAsync(Guid spaceId, Guid threadId, CancellationToken cancellationToken);

    /// <summary>Returns the messages of a thread, oldest first, or null when the thread is not available.</summary>
    Task<IReadOnlyList<MessageInfo>?> ListMessagesAsync(Guid spaceId, Guid threadId, CancellationToken cancellationToken);

    /// <summary>Returns the state of the newest run of a thread. Returns idle when the API cannot answer.</summary>
    Task<RunInfo> GetRunAsync(Guid spaceId, Guid threadId, CancellationToken cancellationToken);

    /// <summary>Stops the active run of a thread. Returns false when the thread is not available.</summary>
    Task<bool> StopRunAsync(Guid spaceId, Guid threadId, CancellationToken cancellationToken);

    /// <summary>Uploads the files, then adds one message that holds the text and the files.</summary>
    Task<ChatResult> SendAsync(Guid spaceId, Guid threadId, string text, string? nonce, IReadOnlyList<UploadFile> files, CancellationToken cancellationToken);

    /// <summary>Approves or denies a tool call. Returns false when the approval is not available or has a decision already.</summary>
    Task<bool> DecideApprovalAsync(Guid spaceId, Guid approvalId, bool approve, CancellationToken cancellationToken);

    /// <summary>Gives a chat a name. An empty name removes it.</summary>
    Task<ChatResult> RenameThreadAsync(Guid spaceId, Guid threadId, string title, CancellationToken cancellationToken);

    /// <summary>Deletes a chat with its messages and files. Returns false when the chat is not available.</summary>
    Task<bool> DeleteThreadAsync(Guid spaceId, Guid threadId, CancellationToken cancellationToken);

    Task<AttachmentFile?> OpenAttachmentAsync(Guid spaceId, Guid attachmentId, CancellationToken cancellationToken);
}
