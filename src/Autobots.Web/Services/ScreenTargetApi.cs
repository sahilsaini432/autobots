using System.Net.Http.Headers;
using Autobots.Serialization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Autobots.Web.Services;

/// <summary>Asks the API whether a screen route path may be forwarded, and to which gateway URL.</summary>
public interface IScreenTargetApi
{
    Task<string?> ResolveAsync(string path, string? query, CancellationToken cancellationToken);
}

/// <summary>
/// Calls the internal screen-target check of the API with the shared screen proxy secret. The API
/// opens the capability, checks the computer and the control lease, and maps the path to the
/// gateway URL. A refusal or a failed call gives null, so the web app refuses fail closed.
/// </summary>
public sealed class ScreenTargetApi(HttpClient http, IConfiguration configuration) : IScreenTargetApi
{
    public async Task<string?> ResolveAsync(string path, string? query, CancellationToken cancellationToken)
    {
        var secret = configuration["SCREEN_PROXY_SECRET"] ?? "";
        if (secret.Length == 0)
        {
            return null;
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/internal/screen-target");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
            request.Content = HttpJson.Content(new { path, query });
            using var response = await http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var document = await response.Content.ReadJsonAsync<JObject>(cancellationToken);
            var url = document?["url"]?.Value<string>();
            return string.IsNullOrEmpty(url) ? null : url;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException)
        {
            return null;
        }
    }
}
