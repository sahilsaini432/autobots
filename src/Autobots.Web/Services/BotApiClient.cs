using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Autobots.Web.Services;

/// <summary>Calls the bot API with the cookie session of the current browser request.</summary>
public sealed class BotApiClient(HttpClient http, IHttpContextAccessor accessor) : IBotApiClient
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The bot as the API sends it. The model fields are not shown in the form, but an update must send them back.</summary>
    private sealed record BotDto(
        Guid Id, string Name, string? Description, string? Instructions, string? Color,
        Guid? ModelConnectionId = null, string? ModelId = null, string? ThinkingLevel = null, Guid? ComputerId = null);

    public async Task<IReadOnlyList<BotInfo>> ListAsync(Guid spaceId, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(HttpMethod.Get, Path(spaceId), null, cancellationToken);
            var bots = response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<List<BotDto>>(Json, cancellationToken) : null;
            return bots?.Select(ToInfo).ToList() ?? [];
        }
        catch (Exception e) when (e is HttpRequestException or JsonException)
        {
            return [];
        }
    }

    public async Task<BotResult> GetAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, Path(spaceId, botId), null, cancellationToken);
        return await ToResultAsync(response, cancellationToken);
    }

    public async Task<BotResult> CreateAsync(Guid spaceId, BotInput input, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Post, Path(spaceId), input, cancellationToken);
        return await ToResultAsync(response, cancellationToken);
    }

    public async Task<BotResult> UpdateAsync(Guid spaceId, Guid botId, BotInput input, CancellationToken cancellationToken)
    {
        // The API replaces all fields on save, so read the current bot and send back the fields that the form does not show.
        using var current = await SendAsync(HttpMethod.Get, Path(spaceId, botId), null, cancellationToken);
        if (!current.IsSuccessStatusCode)
        {
            return await ToResultAsync(current, cancellationToken);
        }

        var bot = await current.Content.ReadFromJsonAsync<BotDto>(Json, cancellationToken);
        var body = new
        {
            input.Name,
            input.Description,
            input.Instructions,
            input.Color,
            bot?.ModelConnectionId,
            bot?.ModelId,
            bot?.ThinkingLevel,
            bot?.ComputerId,
        };
        using var response = await SendAsync(HttpMethod.Put, Path(spaceId, botId), body, cancellationToken);
        return await ToResultAsync(response, cancellationToken);
    }

    public async Task<BotResult> ArchiveAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Delete, Path(spaceId, botId), null, cancellationToken);
        return await ToResultAsync(response, cancellationToken);
    }

    private static string Path(Guid spaceId, Guid? botId = null) => $"/api/spaces/{spaceId}/bots" + (botId is { } id ? $"/{id}" : "");

    private static BotInfo ToInfo(BotDto b) => new(b.Id, b.Name, b.Description ?? "", b.Instructions ?? "", b.Color ?? "");

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: Json);
        }

        var cookie = accessor.HttpContext?.Request.Headers.Cookie.ToString();
        if (!string.IsNullOrEmpty(cookie))
        {
            request.Headers.TryAddWithoutValidation("Cookie", cookie);
        }

        return http.SendAsync(request, cancellationToken);
    }

    private static async Task<BotResult> ToResultAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            var bot = response.StatusCode == HttpStatusCode.NoContent
                ? null
                : await response.Content.ReadFromJsonAsync<BotDto>(Json, cancellationToken);
            return new BotResult(true, null, bot is null ? null : ToInfo(bot));
        }

        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
        {
            return new BotResult(false, "This bot is not available.", Missing: true);
        }

        return new BotResult(false, await ReadErrorAsync(response, cancellationToken));
    }

    private static async Task<string> ReadErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            if (document.RootElement.TryGetProperty("error", out var error) && error.GetString() is { Length: > 0 } text)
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
