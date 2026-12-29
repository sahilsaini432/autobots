using Autobots.Web.Services;

namespace Autobots.Web.Tests;

/// <summary>A fake chat API for the web tests. It keeps one thread in memory and records the calls.</summary>
internal sealed class FakeChatApiClient : IChatApiClient
{
    public Guid ThreadId { get; } = Guid.NewGuid();

    public Guid? BotId { get; set; }

    public Guid? GroupId { get; set; }

    public List<MessageInfo> Messages { get; } = [];

    public List<string> Calls { get; } = [];

    public string? SendError { get; set; }

    public string? Title { get; set; }

    public Task<IReadOnlyList<ThreadInfo>> ListThreadsAsync(Guid spaceId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ThreadInfo>>([new ThreadInfo(ThreadId, BotId, "Last words", DateTimeOffset.UtcNow, Title, GroupId)]);

    public Task<ChatResult> CreateThreadAsync(Guid spaceId, Guid? botId, Guid? groupId, CancellationToken cancellationToken)
    {
        Calls.Add(groupId is { } group ? $"create group {group}" : $"create {botId}");
        BotId = botId;
        GroupId = groupId;
        return Task.FromResult(new ChatResult(true, null, new ThreadInfo(ThreadId, botId, "", DateTimeOffset.UtcNow, null, groupId)));
    }

    public Task<ChatResult> GetThreadAsync(Guid spaceId, Guid threadId, CancellationToken cancellationToken) =>
        Task.FromResult(threadId == ThreadId
            ? new ChatResult(true, null, new ThreadInfo(ThreadId, BotId, "", DateTimeOffset.UtcNow, Title, GroupId))
            : new ChatResult(false, "This chat is not available.", Missing: true));

    public Task<IReadOnlyList<MessageInfo>?> ListMessagesAsync(Guid spaceId, Guid threadId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<MessageInfo>?>(threadId == ThreadId ? Messages.ToList() : null);

    public RunInfo Run { get; set; } = RunInfo.Idle;

    public Task<RunInfo> GetRunAsync(Guid spaceId, Guid threadId, CancellationToken cancellationToken) => Task.FromResult(Run);

    public Task<bool> StopRunAsync(Guid spaceId, Guid threadId, CancellationToken cancellationToken)
    {
        Calls.Add("stop");
        return Task.FromResult(true);
    }

    public async Task<ChatResult> SendAsync(Guid spaceId, Guid threadId, string text, string? nonce, IReadOnlyList<UploadFile> files, CancellationToken cancellationToken)
    {
        var names = new List<string>();
        foreach (var file in files)
        {
            using var reader = new StreamReader(file.Content);
            names.Add($"{file.FileName}={await reader.ReadToEndAsync(cancellationToken)}");
        }

        Calls.Add($"send [{text}] nonce={nonce} files={string.Join(",", names)}");
        return SendError is null ? new ChatResult(true, null) : new ChatResult(false, SendError);
    }

    public Task<ChatResult> RenameThreadAsync(Guid spaceId, Guid threadId, string title, CancellationToken cancellationToken)
    {
        Calls.Add($"rename [{title}]");
        Title = string.IsNullOrWhiteSpace(title) ? null : title;
        return Task.FromResult(threadId == ThreadId ? new ChatResult(true, null) : new ChatResult(false, "This chat is not available.", Missing: true));
    }

    public Task<bool> DeleteThreadAsync(Guid spaceId, Guid threadId, CancellationToken cancellationToken)
    {
        Calls.Add("delete");
        return Task.FromResult(threadId == ThreadId);
    }

    public Task<bool> DecideApprovalAsync(Guid spaceId, Guid approvalId, bool approve, CancellationToken cancellationToken)
    {
        Calls.Add($"{(approve ? "approve" : "deny")} {approvalId}");
        return Task.FromResult(true);
    }

    public Task<AttachmentFile?> OpenAttachmentAsync(Guid spaceId, Guid attachmentId, CancellationToken cancellationToken) =>
        Task.FromResult<AttachmentFile?>(new AttachmentFile("a.txt", "text/plain", new MemoryStream("file body"u8.ToArray())));
}
