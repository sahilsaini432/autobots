using System.Net;
using System.Net.Http.Headers;
using Autobots.Serialization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Autobots.Web.Services;

/// <summary>Calls the chat API with the cookie session of the current browser request.</summary>
public sealed class ChatApiClient(HttpClient http, IHttpContextAccessor accessor) : IChatApiClient
{
    private sealed record ThreadDto(Guid Id, Guid? BotId, string? Preview, DateTimeOffset LastMessageAt, string? Title, Guid? GroupId = null);

    private sealed record BlockDto(
        string Type, string? Text, Guid? Id, string? FileName, long SizeBytes,
        string? Name = null, string? Status = null, JObject? Arguments = null, string? Result = null, Guid? ApprovalId = null);

    private sealed record MessageDto(Guid Id, int Seq, string Role, List<BlockDto>? Blocks, DateTimeOffset CreatedAt, Guid? BotId = null);

    private sealed record RunDto(string Status, string? Error, List<RunBotDto>? Bots = null);

    private sealed record RunBotDto(Guid BotId, string Status, string? Error);

    private sealed record AttachmentDto(Guid Id);

    public async Task<IReadOnlyList<ThreadInfo>> ListThreadsAsync(Guid spaceId, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(HttpMethod.Get, Path(spaceId, "threads"), null, cancellationToken);
            var threads = response.IsSuccessStatusCode ? await response.Content.ReadJsonAsync<List<ThreadDto>>(cancellationToken) : null;
            return threads?.Select(ToInfo).ToList() ?? [];
        }
        catch (Exception e) when (e is HttpRequestException or JsonException)
        {
            return [];
        }
    }

    public async Task<ChatResult> CreateThreadAsync(Guid spaceId, Guid? botId, Guid? groupId, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Post, Path(spaceId, "threads"), HttpJson.Content(new { botId, groupId }), cancellationToken);
        return await ToResultAsync(response, cancellationToken);
    }

    public async Task<ChatResult> GetThreadAsync(Guid spaceId, Guid threadId, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, Path(spaceId, $"threads/{threadId}"), null, cancellationToken);
        return await ToResultAsync(response, cancellationToken);
    }

    public async Task<IReadOnlyList<MessageInfo>?> ListMessagesAsync(Guid spaceId, Guid threadId, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, Path(spaceId, $"threads/{threadId}/messages"), null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var messages = await response.Content.ReadJsonAsync<List<MessageDto>>(cancellationToken) ?? [];
        return messages.Select(m => new MessageInfo(
            m.Id,
            m.Seq,
            m.Role,
            (m.Blocks ?? []).Select(ToInfo).ToList(),
            m.CreatedAt,
            m.BotId)).ToList();
    }

    public async Task<RunInfo> GetRunAsync(Guid spaceId, Guid threadId, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(HttpMethod.Get, Path(spaceId, $"threads/{threadId}/run"), null, cancellationToken);
            var run = response.IsSuccessStatusCode ? await response.Content.ReadJsonAsync<RunDto>(cancellationToken) : null;
            return run is null ? RunInfo.Idle : new RunInfo(run.Status, run.Error, run.Bots?.Select(b => new RunBotInfo(b.BotId, b.Status, b.Error)).ToList());
        }
        catch (Exception e) when (e is HttpRequestException or JsonException)
        {
            return RunInfo.Idle;
        }
    }

    public async Task<bool> StopRunAsync(Guid spaceId, Guid threadId, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Post, Path(spaceId, $"threads/{threadId}/run/stop"), null, cancellationToken);
        return response.IsSuccessStatusCode;
    }

    public async Task<ChatResult> SendAsync(Guid spaceId, Guid threadId, string text, string? nonce, IReadOnlyList<UploadFile> files, CancellationToken cancellationToken)
    {
        var ids = new List<Guid>();
        foreach (var file in files)
        {
            using var form = new MultipartFormDataContent();
            var content = new StreamContent(file.Content);
            content.Headers.ContentType = MediaTypeHeaderValue.TryParse(file.ContentType, out var type) ? type : new MediaTypeHeaderValue("application/octet-stream");
            form.Add(content, "file", file.FileName);
            using var upload = await SendAsync(HttpMethod.Post, Path(spaceId, "attachments"), form, cancellationToken);
            if (!upload.IsSuccessStatusCode)
            {
                return await FailedAsync(upload, cancellationToken);
            }

            ids.Add((await upload.Content.ReadJsonAsync<AttachmentDto>(cancellationToken))!.Id);
        }

        using var response = await SendAsync(
            HttpMethod.Post,
            Path(spaceId, $"threads/{threadId}/messages"),
            HttpJson.Content(new { text, attachmentIds = ids, clientNonce = nonce }),
            cancellationToken);
        return response.IsSuccessStatusCode ? new ChatResult(true, null) : await FailedAsync(response, cancellationToken);
    }

    public async Task<bool> DecideApprovalAsync(Guid spaceId, Guid approvalId, bool approve, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Post, Path(spaceId, $"approvals/{approvalId}/{(approve ? "approve" : "deny")}"), null, cancellationToken);
        return response.IsSuccessStatusCode;
    }

    public async Task<ChatResult> RenameThreadAsync(Guid spaceId, Guid threadId, string title, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Patch, Path(spaceId, $"threads/{threadId}"), HttpJson.Content(new { title }), cancellationToken);
        return await ToResultAsync(response, cancellationToken);
    }

    public async Task<bool> DeleteThreadAsync(Guid spaceId, Guid threadId, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Delete, Path(spaceId, $"threads/{threadId}"), null, cancellationToken);
        return response.IsSuccessStatusCode;
    }

    public async Task<AttachmentFile?> OpenAttachmentAsync(Guid spaceId, Guid attachmentId, CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Get, Path(spaceId, $"attachments/{attachmentId}"), null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            response.Dispose();
            return null;
        }

        var name = response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName ?? "file";
        var body = await response.Content.ReadAsStreamAsync(cancellationToken);
        return new AttachmentFile(name.Trim('"'), response.Content.Headers.ContentType?.MediaType ?? "application/octet-stream", new ResponseStream(body, response));
    }

    private static string Path(Guid spaceId, string rest) => $"/api/spaces/{spaceId}/{rest}";

    private static BlockInfo ToInfo(BlockDto b) => new(
        b.Type, b.Text ?? "", b.Type == "attachment" ? b.Id : null, b.FileName ?? "", b.SizeBytes,
        b.Name ?? "", b.Status ?? "", ArgumentText(b.Arguments), b.Result ?? "", b.ApprovalId, b.Arguments?.ToString(Formatting.None) ?? "");

    /// <summary>A short text of the arguments of a call: the values only, so a person sees what the tool acts on.</summary>
    private static string ArgumentText(JObject? arguments) =>
        arguments is null ? "" : string.Join(", ", arguments.Properties().Select(p => p.Value.ToString(Formatting.None).Trim('"')));

    private static ThreadInfo ToInfo(ThreadDto t) => new(t.Id, t.BotId, t.Preview ?? "", t.LastMessageAt, t.Title, t.GroupId);

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, HttpContent? body, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(method, path) { Content = body };
        var cookie = accessor.HttpContext?.Request.Headers.Cookie.ToString();
        if (!string.IsNullOrEmpty(cookie))
        {
            request.Headers.TryAddWithoutValidation("Cookie", cookie);
        }

        // A download streams, so the caller owns the response.
        return http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    private static async Task<ChatResult> ToResultAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            var thread = await response.Content.ReadJsonAsync<ThreadDto>(cancellationToken);
            return new ChatResult(true, null, thread is null ? null : ToInfo(thread));
        }

        return await FailedAsync(response, cancellationToken);
    }

    private static async Task<ChatResult> FailedAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
        {
            return new ChatResult(false, "This chat is not available.", Missing: true);
        }

        try
        {
            var document = Json.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            if (document["error"] is JValue { Type: JTokenType.String } error && (string?)error is { Length: > 0 } text)
            {
                return new ChatResult(false, text);
            }
        }
        catch (JsonException)
        {
        }

        return new ChatResult(false, "Something went wrong. Try again.");
    }

    /// <summary>Disposes the HTTP response when the caller disposes the stream.</summary>
    private sealed class ResponseStream(Stream inner, HttpResponseMessage response) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
                response.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
