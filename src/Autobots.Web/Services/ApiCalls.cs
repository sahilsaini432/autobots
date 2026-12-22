using Autobots.Serialization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Autobots.Web.Services;

/// <summary>Sends a request to the API with the cookie session of the current browser request, and reads its error.</summary>
public static class ApiCalls
{
    /// <summary>Sends a request. A prepared body, such as a multipart form, is sent as it is; any other body is written as JSON.</summary>
    public static Task<HttpResponseMessage> SendAsync(HttpClient http, IHttpContextAccessor accessor, HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(method, path);
        if (body is HttpContent content)
        {
            request.Content = content;
        }
        else if (body is not null)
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

    /// <summary>Reads the body of a JSON answer, or null when the request failed.</summary>
    public static async Task<T?> ReadAsync<T>(HttpClient http, IHttpContextAccessor accessor, string path, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            using var response = await SendAsync(http, accessor, HttpMethod.Get, path, null, cancellationToken);
            return response.IsSuccessStatusCode ? await response.Content.ReadJsonAsync<T>(cancellationToken) : null;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Sends a change. Returns null on success, or the error text for the person.</summary>
    public static async Task<string?> ChangeAsync(HttpClient http, IHttpContextAccessor accessor, HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(http, accessor, method, path, body, cancellationToken);
        return response.IsSuccessStatusCode ? null : await ReadErrorAsync(response, cancellationToken);
    }

    public static async Task<string> ReadErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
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
