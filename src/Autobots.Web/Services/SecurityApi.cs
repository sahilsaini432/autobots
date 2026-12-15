using System.Text;
using Autobots.Serialization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Autobots.Web.Services;

/// <summary>Calls the account security endpoints of the API with the cookies of the current browser request.</summary>
public sealed class SecurityApi(HttpClient http, IHttpContextAccessor accessor) : ISecurityApi
{
    public async Task<IReadOnlyList<ApiKeyItem>> ListApiKeysAsync(CancellationToken cancellationToken) =>
        await ReadListAsync<ApiKeyItem>("/api/api-keys", cancellationToken);

    public async Task<NewApiKey?> CreateApiKeyAsync(string name, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Post, "/api/api-keys", Json.Serialize(new { name }), cancellationToken);
        return response.IsSuccessStatusCode ? await response.Content.ReadJsonAsync<NewApiKey>(cancellationToken) : null;
    }

    public async Task RevokeApiKeyAsync(Guid id, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Delete, $"/api/api-keys/{id}", null, cancellationToken);
    }

    public async Task<IReadOnlyList<PasskeyItem>> ListPasskeysAsync(CancellationToken cancellationToken) =>
        await ReadListAsync<PasskeyItem>("/api/passkeys", cancellationToken);

    public async Task RemovePasskeyAsync(string id, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Delete, $"/api/passkeys/{Uri.EscapeDataString(id)}", null, cancellationToken);
    }

    public Task<ProxyResult> PasskeyCreationOptionsAsync(CancellationToken cancellationToken) =>
        ProxyAsync("/api/passkeys/creation-options", "{}", cancellationToken);

    public Task<ProxyResult> RegisterPasskeyAsync(string credentialJson, string? name, CancellationToken cancellationToken) =>
        ProxyAsync("/api/passkeys", $"{{\"credential\":{credentialJson},\"name\":{Json.Serialize(name)}}}", cancellationToken);

    public Task<ProxyResult> PasskeyRequestOptionsAsync(CancellationToken cancellationToken) =>
        ProxyAsync("/api/passkeys/request-options", "{}", cancellationToken);

    public Task<ProxyResult> PasskeySignInAsync(string credentialJson, CancellationToken cancellationToken) =>
        ProxyAsync("/api/passkeys/sign-in", $"{{\"credential\":{credentialJson}}}", cancellationToken);

    private async Task<IReadOnlyList<T>> ReadListAsync<T>(string path, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
            return response.IsSuccessStatusCode ? await response.Content.ReadJsonAsync<List<T>>(cancellationToken) ?? [] : [];
        }
        catch (Exception e) when (e is HttpRequestException or JsonException)
        {
            return [];
        }
    }

    private async Task<ProxyResult> ProxyAsync(string path, string json, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Post, path, json, cancellationToken);
        var cookies = response.Headers.TryGetValues("Set-Cookie", out var values) ? values.ToList() : [];
        return new ProxyResult((int)response.StatusCode, await response.Content.ReadAsStringAsync(cancellationToken), cookies);
    }

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? json, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(method, path);
        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        var cookie = accessor.HttpContext?.Request.Headers.Cookie.ToString();
        if (!string.IsNullOrEmpty(cookie))
        {
            request.Headers.TryAddWithoutValidation("Cookie", cookie);
        }

        return http.SendAsync(request, cancellationToken);
    }
}
