using System.Net;
using Autobots.Serialization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Autobots.Web.Services;

/// <summary>Calls the API with the cookie session of the current browser request.</summary>
public sealed class ApiClient(HttpClient http, IHttpContextAccessor accessor) : IApiClient
{
    public async Task<AccountInfo?> GetMeAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(HttpMethod.Get, "/api/me", null, cancellationToken);
            return response.IsSuccessStatusCode ? await response.Content.ReadJsonAsync<AccountInfo>(cancellationToken) : null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<SpaceInfo>> GetSpacesAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(HttpMethod.Get, "/api/spaces", null, cancellationToken);
            return response.IsSuccessStatusCode
                ? await response.Content.ReadJsonAsync<List<SpaceInfo>>(cancellationToken) ?? []
                : [];
        }
        catch (Exception e) when (e is HttpRequestException or JsonException)
        {
            return [];
        }
    }

    public async Task<AuthResult> SignUpAsync(string email, string password, string name, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Post, "/api/auth/sign-up", new { email, password, name }, cancellationToken);
        return await ToResultAsync(response, cancellationToken);
    }

    public async Task<AuthResult> SignInAsync(string email, string password, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Post, "/api/auth/sign-in", new { email, password, useCookies = true }, cancellationToken);
        return await ToResultAsync(response, cancellationToken);
    }

    public async Task<AuthResult> SignOutAsync(CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Post, "/api/auth/sign-out", null, cancellationToken);
        return await ToResultAsync(response, cancellationToken);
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

    private static async Task<AuthResult> ToResultAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var cookies = response.Headers.TryGetValues("Set-Cookie", out var values) ? values.ToList() : [];
        if (response.IsSuccessStatusCode)
        {
            return new AuthResult(true, null, cookies);
        }

        var error = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "The email or password is wrong.",
            HttpStatusCode.Conflict => "An account with this email exists.",
            HttpStatusCode.BadRequest => await ReadValidationErrorAsync(response, cancellationToken),
            _ => "Something went wrong. Try again.",
        };
        return new AuthResult(false, error, cookies);
    }

    private static async Task<string> ReadValidationErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var document = Json.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            if (document["errors"] is JObject errors)
            {
                var messages = errors.Properties()
                    .SelectMany(p => p.Value is JArray list ? list : [])
                    .Select(v => (string?)v)
                    .Where(m => !string.IsNullOrEmpty(m));
                var text = string.Join(' ', messages);
                if (text.Length > 0)
                {
                    return text;
                }
            }
        }
        catch (JsonException)
        {
        }

        return "Check the details and try again.";
    }
}
