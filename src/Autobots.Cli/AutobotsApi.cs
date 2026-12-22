using System.Net;
using System.Net.Http.Headers;
using Autobots.Serialization;
using Newtonsoft.Json.Linq;

namespace Autobots.Cli;

public sealed record SpaceInfo(Guid Id, string Name);

public sealed record BotInfo(Guid Id, string Name, string? Description);

public sealed record DeviceStart(string DeviceCode, string UserCode, string VerificationPath, int ExpiresIn);

public sealed record SkillInfo(Guid Id, string Name, string Description);

public sealed record SkillInstallResult(IReadOnlyList<string> Added, IReadOnlyList<string> Skipped);

public sealed record IntegrationInfo(Guid Id, string Name, string Transport, string? Url, string? Command);

public sealed record IntegrationTestResult(string Status, string? AuthorizationUrl, IReadOnlyList<string> Tools, string? Error);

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

    public async Task<IReadOnlyList<SkillInfo>> SkillsAsync(Guid spaceId, CancellationToken ct) =>
        (await GetAsync($"api/spaces/{spaceId}/skills", ct)).Select(s => new SkillInfo(Guid.Parse((string)s["id"]!), (string?)s["name"] ?? "", (string?)s["description"] ?? "")).ToList();

    public async Task<SkillInstallResult> UploadSkillPackageAsync(Guid spaceId, Guid? botId, Stream zip, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        var file = new StreamContent(zip);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        form.Add(file, "file", "skill.zip");
        var path = $"api/spaces/{spaceId}/skills/package" + (botId is { } bot ? $"?botId={bot}" : "");
        using var response = await _http.PostAsync(path, form, ct);
        return InstallResult(await ReadAsync(response, ct));
    }

    public async Task<SkillInstallResult> ImportSkillsFromGitHubAsync(Guid spaceId, Guid? botId, string source, CancellationToken ct) =>
        InstallResult(await SendAsync(HttpMethod.Post, $"api/spaces/{spaceId}/skills/github", new { source, botId }, ct));

    public async Task<IReadOnlyList<IntegrationInfo>> IntegrationsAsync(Guid spaceId, CancellationToken ct) =>
        (await GetAsync($"api/spaces/{spaceId}/integrations", ct)).Select(i => new IntegrationInfo(Guid.Parse((string)i["id"]!), (string?)i["name"] ?? "", (string?)i["transport"] ?? "", (string?)i["url"], (string?)i["command"])).ToList();

    public async Task<IntegrationInfo> CreateIntegrationAsync(Guid spaceId, string name, string transport, string? url, string? command, IReadOnlyList<string>? args, IReadOnlyDictionary<string, string>? env, IReadOnlyDictionary<string, string>? headers, CancellationToken ct)
    {
        var created = await SendAsync(HttpMethod.Post, $"api/spaces/{spaceId}/integrations", new { name, transport, url, command, args, env, headers }, ct);
        return new IntegrationInfo(Guid.Parse((string)created["id"]!), (string?)created["name"] ?? name, (string?)created["transport"] ?? transport, (string?)created["url"], (string?)created["command"]);
    }

    public Task AttachIntegrationAsync(Guid spaceId, Guid botId, Guid integrationId, CancellationToken ct) =>
        SendAsync(HttpMethod.Put, $"api/spaces/{spaceId}/bots/{botId}/integrations/{integrationId}", null, ct);

    public async Task<IntegrationTestResult> TestIntegrationAsync(Guid spaceId, Guid integrationId, CancellationToken ct)
    {
        var result = await SendAsync(HttpMethod.Post, $"api/spaces/{spaceId}/integrations/{integrationId}/test", null, ct);
        return new IntegrationTestResult((string?)result["status"] ?? "error", (string?)result["authorizationUrl"], Strings(result["tools"]), (string?)result["error"]);
    }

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

    /// <summary>Finds a bot by its name, without case, in the spaces of the account, or in one space.</summary>
    public static async Task<(Guid SpaceId, Guid BotId)> FindBotAsync(AutobotsApi api, string botName, string? spaceName, CancellationToken cancellationToken)
    {
        var spaces = (await api.SpacesAsync(cancellationToken))
            .Where(s => spaceName is null || string.Equals(s.Name, spaceName, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (spaceName is not null && spaces.Count == 0)
        {
            throw new CliException($"No space is named \"{spaceName}\".");
        }

        var matches = new List<(Guid SpaceId, Guid BotId)>();
        foreach (var space in spaces)
        {
            matches.AddRange((await api.BotsAsync(space.Id, cancellationToken))
                .Where(b => string.Equals(b.Name, botName, StringComparison.OrdinalIgnoreCase))
                .Select(b => (space.Id, b.Id)));
        }

        return matches switch
        {
            [var one] => one,
            [] => throw new CliException($"No bot is named \"{botName}\". Run: autobots bots"),
            _ => throw new CliException($"More than one space has a bot named \"{botName}\". Add --space <name>."),
        };
    }

    /// <summary>Uses the named space, or the only space of the account.</summary>
    public static async Task<SpaceInfo> ResolveSpaceAsync(AutobotsApi api, string? spaceName, CancellationToken cancellationToken)
    {
        var spaces = await api.SpacesAsync(cancellationToken);
        if (spaceName is not null)
        {
            return spaces.FirstOrDefault(s => string.Equals(s.Name, spaceName, StringComparison.OrdinalIgnoreCase))
                ?? throw new CliException($"No space is named \"{spaceName}\".");
        }

        return spaces switch
        {
            [var one] => one,
            [] => throw new CliException("You have no spaces."),
            _ => throw new CliException($"You have more than one space: {string.Join(", ", spaces.Select(s => s.Name))}. Add --space <name>."),
        };
    }

    private static SkillInstallResult InstallResult(JToken result) => new(Strings(result["added"]), Strings(result["skipped"]));

    private static IReadOnlyList<string> Strings(JToken? token) =>
        token as JArray is { } array ? [.. array.Select(item => (string?)item ?? "")] : [];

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
