using System.Net;
using Autobots.Serialization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Autobots.Web.Services;

/// <summary>Calls the bot API with the cookie session of the current browser request.</summary>
public sealed class BotApiClient(HttpClient http, IHttpContextAccessor accessor) : IBotApiClient
{
    /// <summary>The bot as the API sends it. The thinking level and the computer id are not in the form, but an update must send them back.</summary>
    private sealed record BotDto(
        Guid Id, string Name, string? Description, string? Instructions, string? Color,
        Guid? ModelConnectionId = null, string? ModelId = null, string? ThinkingLevel = null, Guid? ComputerId = null, bool UsesComputer = false, bool? ComputerRunning = null);

    public async Task<IReadOnlyList<BotInfo>> ListAsync(Guid spaceId, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(HttpMethod.Get, Path(spaceId), null, cancellationToken);
            var bots = response.IsSuccessStatusCode ? await response.Content.ReadJsonAsync<List<BotDto>>(cancellationToken) : null;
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
        // The API replaces all fields on save, so read the current bot and send back the thinking level and the computer id that the form does not show.
        using var current = await SendAsync(HttpMethod.Get, Path(spaceId, botId), null, cancellationToken);
        if (!current.IsSuccessStatusCode)
        {
            return await ToResultAsync(current, cancellationToken);
        }

        var bot = await current.Content.ReadJsonAsync<BotDto>(cancellationToken);
        var body = new
        {
            input.Name,
            input.Description,
            input.Instructions,
            input.Color,
            input.ModelConnectionId,
            input.ModelId,
            bot?.ThinkingLevel,
            bot?.ComputerId,
            input.UsesComputer,
        };
        using var response = await SendAsync(HttpMethod.Put, Path(spaceId, botId), body, cancellationToken);
        return await ToResultAsync(response, cancellationToken);
    }

    public async Task<BotResult> DeleteAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Delete, Path(spaceId, botId), null, cancellationToken);
        return await ToResultAsync(response, cancellationToken);
    }

    public async Task<IReadOnlyList<ToolInfo>> ListToolsAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(HttpMethod.Get, Path(spaceId, botId) + "/tools", null, cancellationToken);
            return (response.IsSuccessStatusCode ? await response.Content.ReadJsonAsync<List<ToolInfo>>(cancellationToken) : null) ?? [];
        }
        catch (Exception e) when (e is HttpRequestException or JsonException)
        {
            return [];
        }
    }

    public async Task<bool> SetAskFirstAsync(Guid spaceId, Guid botId, string tool, bool askFirst, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Put, Path(spaceId, botId) + $"/tools/{Uri.EscapeDataString(tool)}", new { askFirst }, cancellationToken);
        return response.IsSuccessStatusCode;
    }

    public async Task<IReadOnlyList<SecretInfo>> ListSecretsAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(HttpMethod.Get, Path(spaceId, botId) + "/secrets", null, cancellationToken);
            return (response.IsSuccessStatusCode ? await response.Content.ReadJsonAsync<List<SecretInfo>>(cancellationToken) : null) ?? [];
        }
        catch (Exception e) when (e is HttpRequestException or JsonException)
        {
            return [];
        }
    }

    public async Task<string?> SetSecretAsync(Guid spaceId, Guid botId, string name, string value, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Put, Path(spaceId, botId) + $"/secrets/{Uri.EscapeDataString(name)}", new { value }, cancellationToken);
        return response.IsSuccessStatusCode ? null : await ReadErrorAsync(response, cancellationToken);
    }

    public async Task<bool> DeleteSecretAsync(Guid spaceId, Guid botId, string name, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Delete, Path(spaceId, botId) + $"/secrets/{Uri.EscapeDataString(name)}", null, cancellationToken);
        return response.IsSuccessStatusCode;
    }

    private static string Path(Guid spaceId, Guid? botId = null) => $"/api/spaces/{spaceId}/bots" + (botId is { } id ? $"/{id}" : "");

    private static BotInfo ToInfo(BotDto b) => new(b.Id, b.Name, b.Description ?? "", b.Instructions ?? "", b.Color ?? "", b.UsesComputer, b.ComputerRunning, b.ModelConnectionId, b.ModelId);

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

    private static async Task<BotResult> ToResultAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            var bot = response.StatusCode == HttpStatusCode.NoContent
                ? null
                : await response.Content.ReadJsonAsync<BotDto>(cancellationToken);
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
