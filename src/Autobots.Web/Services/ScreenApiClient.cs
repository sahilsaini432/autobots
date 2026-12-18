using System.Net;
using Autobots.Serialization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Autobots.Web.Services;

/// <summary>Calls the screen API with the cookie session of the current browser request.</summary>
public sealed class ScreenApiClient(HttpClient http, IHttpContextAccessor accessor) : IScreenApiClient
{
    private sealed record ScreenDto(string Url, bool Interactive);

    public Task<ScreenResult> GetAsync(Guid spaceId, Guid botId, bool wake, CancellationToken cancellationToken) =>
        CallAsync(HttpMethod.Get, Path(spaceId, botId) + (wake ? "/url" : "/url?wake=false"), cancellationToken);

    public Task<ScreenResult> TakeoverAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken) =>
        CallAsync(HttpMethod.Post, Path(spaceId, botId) + "/takeover", cancellationToken);

    public Task<ScreenResult> TerminalAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken) =>
        CallAsync(HttpMethod.Post, Path(spaceId, botId) + "/terminal", cancellationToken);

    public Task<ScreenResult> ReleaseAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken) =>
        CallAsync(HttpMethod.Post, Path(spaceId, botId) + "/release", cancellationToken);

    public async Task RenewAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(HttpMethod.Post, Path(spaceId, botId) + "/renew", cancellationToken);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException)
        {
            // The lease ends on its own; the screen goes back to view and the page reloads it.
        }
    }

    private static string Path(Guid spaceId, Guid botId) => $"/api/spaces/{spaceId}/bots/{botId}/screen";

    private async Task<ScreenResult> CallAsync(HttpMethod method, string path, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(method, path, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NoContent)
            {
                return new ScreenResult(true, null, null);
            }

            if (response.IsSuccessStatusCode)
            {
                var screen = await response.Content.ReadJsonAsync<ScreenDto>(cancellationToken);
                return screen is null
                    ? new ScreenResult(false, null, "The screen is not available.")
                    : new ScreenResult(true, new ScreenInfo(screen.Interactive, screen.Url), null);
            }

            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
            {
                return new ScreenResult(false, null, "This screen is not available.");
            }

            return new ScreenResult(false, null, await ReadErrorAsync(response, cancellationToken));
        }
        catch (Exception e) when (e is HttpRequestException or JsonException)
        {
            return new ScreenResult(false, null, "The screen is not available.");
        }
    }

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(method, path);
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
