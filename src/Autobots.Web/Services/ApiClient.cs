using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Autobots.Web.Services;

/// <summary>Calls the API with the cookie session of the current browser request.</summary>
public sealed class ApiClient(HttpClient http, IHttpContextAccessor accessor) : IApiClient
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<AccountInfo?> GetMeAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(HttpMethod.Get, "/api/me", null, cancellationToken);
            return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<AccountInfo>(Json, cancellationToken) : null;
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
                ? await response.Content.ReadFromJsonAsync<List<SpaceInfo>>(Json, cancellationToken) ?? []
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
            request.Content = JsonContent.Create(body, options: Json);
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
            using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            if (document.RootElement.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Object)
            {
                var messages = errors.EnumerateObject()
                    .SelectMany(p => p.Value.ValueKind == JsonValueKind.Array ? p.Value.EnumerateArray() : [])
                    .Select(v => v.GetString())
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
