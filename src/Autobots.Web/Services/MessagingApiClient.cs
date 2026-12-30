using Autobots.Serialization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Autobots.Web.Services;

/// <summary>Calls the messaging API with the cookie session of the current browser request.</summary>
public sealed class MessagingApiClient(HttpClient http, IHttpContextAccessor accessor) : IMessagingApiClient
{
    public async Task<IReadOnlyList<MessagingAppInfo>> AppsAsync(CancellationToken cancellationToken) =>
        (await ReadAsync<List<MessagingAppInfo>>("/api/messaging-apps", cancellationToken) ?? [])
            .Select(app => app with { Fields = app.Fields ?? [] })
            .ToList();

    public async Task<IReadOnlyList<MessagingConnectionInfo>> ConnectionsAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken) =>
        await ReadAsync<List<MessagingConnectionInfo>>(Path(spaceId, botId), cancellationToken) ?? [];

    public Task<MessagingResult> ConnectAsync(Guid spaceId, Guid botId, string provider, IReadOnlyDictionary<string, string> fields, CancellationToken cancellationToken) =>
        WriteAsync(HttpMethod.Put, $"{Path(spaceId, botId)}/{Uri.EscapeDataString(provider)}", new { fields }, cancellationToken);

    public Task<MessagingResult> DisconnectAsync(Guid spaceId, Guid botId, string provider, CancellationToken cancellationToken) =>
        WriteAsync(HttpMethod.Delete, $"{Path(spaceId, botId)}/{Uri.EscapeDataString(provider)}", null, cancellationToken);

    public async Task<MessagingNotificationsInfo> NotificationsAsync(Guid spaceId, Guid botId, string provider, CancellationToken cancellationToken) =>
        await ReadAsync<MessagingNotificationsInfo>($"{Path(spaceId, botId)}/{Uri.EscapeDataString(provider)}/notifications", cancellationToken) ?? new(null, []);

    public Task<MessagingResult> SetNotificationsAsync(Guid spaceId, Guid botId, string provider, Guid? threadId, CancellationToken cancellationToken) =>
        WriteAsync(HttpMethod.Put, $"{Path(spaceId, botId)}/{Uri.EscapeDataString(provider)}/notifications", new { threadId }, cancellationToken);

    private static string Path(Guid spaceId, Guid botId) => $"/api/spaces/{spaceId}/bots/{botId}/messaging";

    private async Task<T?> ReadAsync<T>(string path, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
            return response.IsSuccessStatusCode ? await response.Content.ReadJsonAsync<T>(cancellationToken) : default;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException)
        {
            return default;
        }
    }

    private async Task<MessagingResult> WriteAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(method, path, body, cancellationToken);
            return response.IsSuccessStatusCode ? new MessagingResult(true, null) : new MessagingResult(false, await ReadErrorAsync(response, cancellationToken));
        }
        catch (HttpRequestException)
        {
            return new MessagingResult(false, "Something went wrong. Try again.");
        }
    }

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = HttpJson.Content(body);
        }

        var cookie = accessor.HttpContext?.Request.Headers.Cookie.ToString();
        if (!string.IsNullOrEmpty(cookie))
        {
            request.Headers.TryAddWithoutValidation("Cookie", cookie);
        }

        return http.SendAsync(request, cancellationToken);
    }

    private static async Task<string> ReadErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var document = Json.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            if (document["error"] is JValue { Type: JTokenType.String } error && (string?)error is { Length: > 0 } text)
            {
                return text;
            }
        }
        catch (JsonException)
        {
        }

        return "Something went wrong. Try again.";
    }
}
