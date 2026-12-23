using Autobots.Serialization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Autobots.Web.Services;

/// <summary>Calls the model API with the cookie session of the current browser request.</summary>
public sealed class ModelApiClient(HttpClient http, IHttpContextAccessor accessor) : IModelApiClient
{
    public async Task<IReadOnlyList<ProviderInfo>> ProvidersAsync(CancellationToken cancellationToken) =>
        await ReadAsync<List<ProviderInfo>>(HttpMethod.Get, "/api/model-providers", cancellationToken) ?? [];

    public async Task<IReadOnlyList<ModelConnectionInfo>> ConnectionsAsync(CancellationToken cancellationToken) =>
        await ReadAsync<List<ModelConnectionInfo>>(HttpMethod.Get, "/api/model-connections", cancellationToken) ?? [];

    public async Task<ModelCreateResult> CreateConnectionAsync(ConnectionInput input, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(HttpMethod.Post, "/api/model-connections", input, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return new ModelCreateResult(false, null, await ReadErrorAsync(response, cancellationToken));
            }

            var created = await response.Content.ReadJsonAsync<ModelConnectionInfo>(cancellationToken);
            return created is null
                ? new ModelCreateResult(false, null, "Something went wrong. Try again.")
                : new ModelCreateResult(true, created.Id, null);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException)
        {
            return new ModelCreateResult(false, null, "Something went wrong. Try again.");
        }
    }

    public async Task<ModelOAuthStartResult> StartOAuthAsync(string provider, string? enterpriseDomain, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(
                HttpMethod.Post,
                "/api/model-connections/oauth/start",
                new { provider, enterpriseDomain },
                cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return new ModelOAuthStartResult(false, null, await ReadErrorAsync(response, cancellationToken));
            }

            var session = await response.Content.ReadJsonAsync<ModelOAuthSessionInfo>(cancellationToken);
            return session is null
                ? new ModelOAuthStartResult(false, null, "Could not start sign-in. Try again.")
                : new ModelOAuthStartResult(true, session, null);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException)
        {
            return new ModelOAuthStartResult(false, null, "Could not start sign-in. Try again.");
        }
    }

    public async Task<ModelOAuthStatusResult> OAuthStatusAsync(Guid loginId, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(
                HttpMethod.Get,
                $"/api/model-connections/oauth/{loginId}",
                null,
                cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return new ModelOAuthStatusResult(false, null, await ReadErrorAsync(response, cancellationToken));
            }

            var status = await response.Content.ReadJsonAsync<ModelOAuthStatusInfo>(cancellationToken);
            return status is null
                ? new ModelOAuthStatusResult(false, null, "Could not check sign-in. Try again.")
                : new ModelOAuthStatusResult(true, status, null);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException)
        {
            return new ModelOAuthStatusResult(false, null, "Could not check sign-in. Try again.");
        }
    }

    public async Task<ModelOAuthCompleteResult> CompleteOAuthAsync(Guid loginId, string code, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(
                HttpMethod.Post,
                $"/api/model-connections/oauth/{loginId}/complete",
                new { code },
                cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return new ModelOAuthCompleteResult(false, null, await ReadErrorAsync(response, cancellationToken));
            }

            var status = await response.Content.ReadJsonAsync<ModelOAuthStatusInfo>(cancellationToken);
            return status is null
                ? new ModelOAuthCompleteResult(false, null, "Could not finish sign-in. Try again.")
                : new ModelOAuthCompleteResult(status.Status == "connected", status, status.Error);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException)
        {
            return new ModelOAuthCompleteResult(false, null, "Could not finish sign-in. Try again.");
        }
    }

    public Task<ModelWriteResult> UpdateConnectionAsync(Guid id, ConnectionInput input, CancellationToken cancellationToken) =>
        WriteAsync(HttpMethod.Put, $"/api/model-connections/{id}", input, cancellationToken);

    public async Task<ModelListInfo> ModelsAsync(Guid id, CancellationToken cancellationToken) =>
        await ReadAsync<ModelListInfo>(HttpMethod.Get, $"/api/model-connections/{id}/models", cancellationToken)
        ?? new ModelListInfo([], "Could not load the models.");

    public Task<ModelWriteResult> DeleteConnectionAsync(Guid id, CancellationToken cancellationToken) =>
        WriteAsync(HttpMethod.Delete, $"/api/model-connections/{id}", null, cancellationToken);

    public async Task<ModelTestResult> TestConnectionAsync(Guid id, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(HttpMethod.Post, $"/api/model-connections/{id}/test", new { }, cancellationToken);
            if (response.IsSuccessStatusCode && await response.Content.ReadJsonAsync<ModelTestResult>(cancellationToken) is { } result)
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
            return response.IsSuccessStatusCode ? await response.Content.ReadJsonAsync<T>(cancellationToken) : default;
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
