using System.Net.Http.Json;
using System.Text.Json;

namespace Autobots.Web.Services;

/// <summary>Calls the model API with the cookie session of the current browser request.</summary>
public sealed class ModelApiClient(HttpClient http, IHttpContextAccessor accessor) : IModelApiClient
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<ProviderInfo>> ProvidersAsync(CancellationToken cancellationToken) =>
        await ReadAsync<List<ProviderInfo>>(HttpMethod.Get, "/api/model-providers", cancellationToken) ?? [];

    public async Task<IReadOnlyList<ModelConnectionInfo>> ConnectionsAsync(CancellationToken cancellationToken) =>
        await ReadAsync<List<ModelConnectionInfo>>(HttpMethod.Get, "/api/model-connections", cancellationToken) ?? [];

    public Task<ModelWriteResult> CreateConnectionAsync(ConnectionInput input, CancellationToken cancellationToken) =>
        WriteAsync(HttpMethod.Post, "/api/model-connections", input, cancellationToken);

    public Task<ModelWriteResult> DeleteConnectionAsync(Guid id, CancellationToken cancellationToken) =>
        WriteAsync(HttpMethod.Delete, $"/api/model-connections/{id}", null, cancellationToken);

    public async Task<ModelTestResult> TestConnectionAsync(Guid id, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(HttpMethod.Post, $"/api/model-connections/{id}/test", new { }, cancellationToken);
            if (response.IsSuccessStatusCode && await response.Content.ReadFromJsonAsync<ModelTestResult>(Json, cancellationToken) is { } result)
            {
                return result;
            }

            return new ModelTestResult(false, await ReadErrorAsync(response, cancellationToken));
        }
        catch (Exception e) when (e is HttpRequestException or JsonException)
        {
            return new ModelTestResult(false, "Something went wrong. Try again.");
        }
    }

    public async Task<IReadOnlyList<RoleInfo>> AccountRolesAsync(CancellationToken cancellationToken) =>
        await ReadAsync<List<RoleInfo>>(HttpMethod.Get, "/api/model-roles", cancellationToken) ?? [];

    public async Task<SpaceRolesInfo> SpaceRolesAsync(Guid spaceId, CancellationToken cancellationToken) =>
        await ReadAsync<SpaceRolesInfo>(HttpMethod.Get, $"/api/spaces/{spaceId}/model-roles", cancellationToken) ?? new SpaceRolesInfo([], []);

    public Task<ModelWriteResult> SetRoleAsync(Guid? spaceId, string role, Guid connectionId, string modelId, CancellationToken cancellationToken) =>
        WriteAsync(HttpMethod.Put, RolePath(spaceId, role), new { connectionId, modelId }, cancellationToken);

    public Task<ModelWriteResult> ClearRoleAsync(Guid? spaceId, string role, CancellationToken cancellationToken) =>
        WriteAsync(HttpMethod.Delete, RolePath(spaceId, role), null, cancellationToken);

    private static string RolePath(Guid? spaceId, string role) =>
        (spaceId is { } id ? $"/api/spaces/{id}/model-roles" : "/api/model-roles") + $"/{Uri.EscapeDataString(role)}";

    private async Task<T?> ReadAsync<T>(HttpMethod method, string path, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(method, path, null, cancellationToken);
            return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<T>(Json, cancellationToken) : default;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException)
        {
            return default;
        }
    }

    private async Task<ModelWriteResult> WriteAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(method, path, body, cancellationToken);
            return response.IsSuccessStatusCode ? new ModelWriteResult(true, null) : new ModelWriteResult(false, await ReadErrorAsync(response, cancellationToken));
        }
        catch (HttpRequestException)
        {
            return new ModelWriteResult(false, "Something went wrong. Try again.");
        }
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
