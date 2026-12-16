using System.Net;
using Autobots.Serialization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Autobots.Web.Services;

/// <summary>Calls the computer API with the cookie session of the current browser request.</summary>
public sealed class ComputerApiClient(HttpClient http, IHttpContextAccessor accessor) : IComputerApiClient
{
    private sealed record SettingsDto(string? Provider, List<ComputerProviderInfo> Providers);

    public async Task<ComputerSettingsInfo?> GetSettingsAsync(Guid spaceId, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(HttpMethod.Get, $"/api/spaces/{spaceId}/computers/settings", null, cancellationToken);
            var settings = response.IsSuccessStatusCode ? await response.Content.ReadJsonAsync<SettingsDto>(cancellationToken) : null;
            return settings is null ? null : new ComputerSettingsInfo(settings.Provider, settings.Providers);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException)
        {
            return null;
        }
    }

    public Task<ComputerResult> SetProviderAsync(Guid spaceId, string provider, CancellationToken cancellationToken) =>
        CallAsync(HttpMethod.Put, $"/api/spaces/{spaceId}/computers/settings", new { provider }, cancellationToken);

    public Task<ComputerResult> DeleteAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken) =>
        CallAsync(HttpMethod.Delete, $"/api/spaces/{spaceId}/bots/{botId}/computer", null, cancellationToken);

    private async Task<ComputerResult> CallAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(method, path, body, cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            return new ComputerResult(true, null);
        }

        return response.StatusCode == HttpStatusCode.Forbidden
            ? new ComputerResult(false, "Only an admin of the space can change computers.")
            : new ComputerResult(false, await ReadErrorAsync(response, cancellationToken));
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
