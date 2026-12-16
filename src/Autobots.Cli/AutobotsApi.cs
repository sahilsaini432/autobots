using System.Net;
using System.Net.Http.Headers;
using Autobots.Serialization;
using Newtonsoft.Json.Linq;

namespace Autobots.Cli;

public sealed record SpaceInfo(Guid Id, string Name);

public sealed record BotInfo(Guid Id, string Name, string? Description);

public sealed record DeviceStart(string DeviceCode, string UserCode, string VerificationPath, int ExpiresIn);

/// <summary>The calls of the CLI. The server is the address of the web app, which forwards <c>/api</c> to the API.</summary>
public sealed class AutobotsApi : IDisposable
{
    private readonly HttpClient _http;

    public AutobotsApi(string server, string? apiKey, HttpMessageHandler? handler = null)
    {
        Server = NormalizeServer(server);
        // The device token request waits for up to 50 seconds on the server.
        _http = new HttpClient(handler ?? new SocketsHttpHandler(), disposeHandler: handler is null) { BaseAddress = new Uri(Server + "/"), Timeout = TimeSpan.FromSeconds(90) };
        if (apiKey is not null)
        {
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }
    }

    public string Server { get; }

    public static string NormalizeServer(string server)
    {
        var text = server.Trim().TrimEnd('/');
        return Uri.TryCreate(text, UriKind.Absolute, out var url) && url.Scheme is "http" or "https"
            ? text
            : throw new CliException("The server must be a full address, for example https://autobots.example.com.");
    }

    public async Task<string> MeAsync(CancellationToken ct)
    {
        var me = await GetAsync("api/me", ct);
        return (string?)me["email"] ?? (string?)me["name"] ?? "";
    }

    public async Task<IReadOnlyList<SpaceInfo>> SpacesAsync(CancellationToken ct) =>
        (await GetAsync("api/spaces", ct)).Select(s => new SpaceInfo(Guid.Parse((string)s["id"]!), (string?)s["name"] ?? "")).ToList();

    public async Task<IReadOnlyList<BotInfo>> BotsAsync(Guid spaceId, CancellationToken ct) =>
        (await GetAsync($"api/spaces/{spaceId}/bots", ct)).Select(b => new BotInfo(Guid.Parse((string)b["id"]!), (string?)b["name"] ?? "", (string?)b["description"])).ToList();

    public async Task<Guid> CreateThreadAsync(Guid spaceId, Guid botId, CancellationToken ct) =>
        Guid.Parse((string)(await SendAsync(HttpMethod.Post, $"api/spaces/{spaceId}/threads", new { botId }, ct))["id"]!);

    /// <summary>Returns the seq of the new user message.</summary>
    public async Task<int> SendMessageAsync(Guid spaceId, Guid threadId, string text, CancellationToken ct) =>
        (int)(await SendAsync(HttpMethod.Post, $"api/spaces/{spaceId}/threads/{threadId}/messages", new { text, clientNonce = Guid.NewGuid().ToString("N") }, ct))["seq"]!;

    public async Task<JArray> MessagesAfterAsync(Guid spaceId, Guid threadId, int afterSeq, CancellationToken ct) =>
        (JArray)await GetAsync($"api/spaces/{spaceId}/threads/{threadId}/messages?afterSeq={afterSeq}", ct);

    /// <summary>The state of the run of the thread: <c>queued</c>, <c>running</c>, <c>waiting</c>, <c>completed</c>, <c>failed</c>, <c>cancelled</c> or <c>none</c>.</summary>
    public async Task<(string Status, string? Error)> RunStateAsync(Guid spaceId, Guid threadId, CancellationToken ct)
    {
        var state = await GetAsync($"api/spaces/{spaceId}/threads/{threadId}/run", ct);
        return ((string?)state["status"] ?? "none", (string?)state["error"]);
    }

    public Task StopRunAsync(Guid spaceId, Guid threadId, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"api/spaces/{spaceId}/threads/{threadId}/run/stop", null, ct);

    public async Task<DeviceStart> StartDeviceLoginAsync(CancellationToken ct) =>
        (await SendAsync(HttpMethod.Post, "api/auth/device/start", null, ct)).ToObject<DeviceStart>()!;

    /// <summary>Waits for the decision on a device code. Returns the API key, or null while the code waits.</summary>
    public async Task<string?> DeviceTokenAsync(string deviceCode, CancellationToken ct)
    {
        using var response = await _http.PostAsync("api/auth/device/token", HttpJson.Content(new { deviceCode }), ct);
        if (response.StatusCode == HttpStatusCode.Accepted)
        {
            return null;
        }

        return (string?)(await ReadAsync(response, ct))["apiKey"];
    }

    public void Dispose() => _http.Dispose();

    private async Task<JToken> GetAsync(string path, CancellationToken ct)
    {
        using var response = await _http.GetAsync(path, ct);
        return await ReadAsync(response, ct);
    }

    private async Task<JToken> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : HttpJson.Content(body) };
        using var response = await _http.SendAsync(request, ct);
        return await ReadAsync(response, ct);
    }

    private static async Task<JToken> ReadAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var text = await response.Content.ReadAsStringAsync(ct);
        if (response.IsSuccessStatusCode)
        {
            return text.Length == 0 ? new JObject() : Json.Parse(text);
        }

        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new CliException("The server refused the API key. Run: autobots login");
        }

        string? error = null;
        try
        {
            error = (string?)Json.Parse(text)["error"];
        }
        catch (Newtonsoft.Json.JsonException)
        {
            // The body is not JSON. The status code tells the problem.
        }

        throw new CliException(error ?? $"The server answered with status {(int)response.StatusCode}.");
    }
}
