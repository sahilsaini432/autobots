using System.Net;
using Autobots.Serialization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Polly.Timeout;

namespace Autobots.Web.Services;

/// <summary>Calls the integration API with the cookie session of the current browser request.</summary>
public sealed class IntegrationApiClient(HttpClient http, IHttpContextAccessor accessor) : IIntegrationApiClient
{
    private sealed record IntegrationDto(Guid Id, string Name, string Transport, string? Url, string? Command, bool Authorized, List<Guid> BotIds);

    private sealed record CatalogDto(string Id, string Name, string Description);

    private sealed record ImportDto(string Repository, List<string> Skills, List<string> Servers, List<string> Skipped);

    private sealed record CapabilitiesDto(bool DomainSearch);

    private sealed record AuthDto(string Type, string? HeaderName, string? Note);

    private sealed record SurfaceDto(string Kind, string Slug, string? Source, AuthDto? Auth);

    private sealed record ResultDto(string Domain, string Name, string Description, string? PageUrl, List<SurfaceDto> Surfaces);

    private sealed record TestDto(string Status, string? AuthorizationUrl, List<string>? Tools, string? Error);

    public async Task<IReadOnlyList<IntegrationInfo>> ListAsync(Guid spaceId, CancellationToken cancellationToken)
    {
        var rows = await ReadAsync<List<IntegrationDto>>(HttpMethod.Get, Path(spaceId), cancellationToken);
        return rows?.Select(i => new IntegrationInfo(i.Id, i.Name, i.Transport, i.Url, i.Command, i.Authorized, i.BotIds)).ToList() ?? [];
    }

    public async Task<IReadOnlyList<CatalogIntegrationInfo>> CatalogAsync(Guid spaceId, CancellationToken cancellationToken)
    {
        var rows = await ReadAsync<List<CatalogDto>>(HttpMethod.Get, Path(spaceId) + "/catalog", cancellationToken);
        return rows?.Select(i => new CatalogIntegrationInfo(i.Id, i.Name, i.Description)).ToList() ?? [];
    }

    public async Task<bool> DomainSearchAsync(Guid spaceId, CancellationToken cancellationToken) =>
        (await ReadAsync<CapabilitiesDto>(HttpMethod.Get, Path(spaceId) + "/capabilities", cancellationToken))?.DomainSearch == true;

    public async Task<CatalogSearchResult> SearchCatalogAsync(Guid spaceId, string query, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(HttpMethod.Get, $"{Path(spaceId)}/catalog/search?q={Uri.EscapeDataString(query)}", null, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return new CatalogSearchResult(false, [], await ReadErrorAsync(response, cancellationToken));
            }

            var rows = await response.Content.ReadJsonAsync<List<ResultDto>>(cancellationToken) ?? [];
            return new CatalogSearchResult(true, [.. rows.Select(r => new CatalogResultInfo(
                r.Domain, r.Name, r.Description, r.PageUrl,
                [.. r.Surfaces.Select(s => new CatalogSurfaceInfo(s.Kind, s.Slug, s.Source, s.Auth?.Type, s.Auth?.HeaderName, s.Auth?.Note))]))], null);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException)
        {
            return new CatalogSearchResult(false, [], "Something went wrong. Try again.");
        }
    }

    public async Task<GitHubImportOutcome> ImportFromGitHubAsync(Guid spaceId, string source, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(HttpMethod.Post, $"{Path(spaceId)}/github-import", new { source }, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return new GitHubImportOutcome(false, await ReadErrorAsync(response, cancellationToken));
            }

            var dto = await response.Content.ReadJsonAsync<ImportDto>(cancellationToken);
            return dto is null
                ? new GitHubImportOutcome(false, "Something went wrong. Try again.")
                : new GitHubImportOutcome(true, null, dto.Repository, dto.Skills, dto.Servers, dto.Skipped);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException)
        {
            return new GitHubImportOutcome(false, "Something went wrong. Try again.");
        }
    }

    public Task<IntegrationResult> CreateAsync(Guid spaceId, IntegrationInput input, CancellationToken cancellationToken)
    {
        // A catalog entry fills the address and the transport. A person can type a name for it.
        object body = input.CatalogId is { Length: > 0 }
            ? new { catalogId = input.CatalogId, name = string.IsNullOrWhiteSpace(input.Name) ? null : input.Name }
            : input.Type == "computer"
                ? new
                {
                    name = input.Name,
                    transport = "computer",
                    command = input.Command,
                    args = input.Args ?? [],
                    env = input.Env?.ToDictionary(p => p.Key, p => p.Value) ?? new Dictionary<string, string>(),
                }
                : new
                {
                    name = input.Name,
                    transport = input.Type is "openapi" or "graphql" ? input.Type : "http",
                    url = input.Url,
                    headers = Headers(input),
                    oauthClientId = input.AuthMode == "oauth" && !string.IsNullOrWhiteSpace(input.OAuthClientId) ? input.OAuthClientId.Trim() : null,
                    oauthClientSecret = input.AuthMode == "oauth" && !string.IsNullOrWhiteSpace(input.OAuthClientSecret) ? input.OAuthClientSecret.Trim() : null,
                };
        return CallAsync(HttpMethod.Post, Path(spaceId), body, cancellationToken);
    }

    private static Dictionary<string, string>? Headers(IntegrationInput input)
    {
        var mode = string.IsNullOrEmpty(input.AuthMode) ? (string.IsNullOrWhiteSpace(input.AccessToken) ? "none" : "bearer") : input.AuthMode;
        return mode switch
        {
            "bearer" when !string.IsNullOrWhiteSpace(input.AccessToken) => new() { ["Authorization"] = "Bearer " + input.AccessToken.Trim() },
            "header" when !string.IsNullOrWhiteSpace(input.HeaderName) => new() { [input.HeaderName.Trim()] = input.HeaderValue ?? "" },
            _ => null,
        };
    }

    public Task<IntegrationResult> DeleteAsync(Guid spaceId, Guid integrationId, CancellationToken cancellationToken) =>
        CallAsync(HttpMethod.Delete, $"{Path(spaceId)}/{integrationId}", null, cancellationToken);

    public async Task<IntegrationTestInfo?> TestAsync(Guid spaceId, Guid integrationId, CancellationToken cancellationToken)
    {
        try
        {
            var result = await ReadAsync<TestDto>(HttpMethod.Post, $"{Path(spaceId)}/{integrationId}/test", cancellationToken);
            return result is null ? null : new IntegrationTestInfo(result.Status, result.AuthorizationUrl, result.Tools ?? [], result.Error);
        }
        catch (TimeoutRejectedException)
        {
            return new IntegrationTestInfo("error", null, [], "The server did not answer in time.");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new IntegrationTestInfo("error", null, [], "The server did not answer in time.");
        }
    }

    public Task<IntegrationResult> CompleteOAuthAsync(Guid spaceId, Guid integrationId, string code, CancellationToken cancellationToken) =>
        CallAsync(HttpMethod.Post, $"{Path(spaceId)}/{integrationId}/oauth", new { code }, cancellationToken);

    public Task<IntegrationResult> SetAttachedAsync(Guid spaceId, Guid botId, Guid integrationId, bool attached, CancellationToken cancellationToken) =>
        CallAsync(attached ? HttpMethod.Put : HttpMethod.Delete, $"/api/spaces/{spaceId}/bots/{botId}/integrations/{integrationId}", null, cancellationToken);

    private static string Path(Guid spaceId) => $"/api/spaces/{spaceId}/integrations";

    private async Task<T?> ReadAsync<T>(HttpMethod method, string path, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            using var response = await SendAsync(method, path, null, cancellationToken);
            return response.IsSuccessStatusCode ? await response.Content.ReadJsonAsync<T>(cancellationToken) : null;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException)
        {
            return null;
        }
    }

    private async Task<IntegrationResult> CallAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(method, path, body, cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            return new IntegrationResult(true, null);
        }

        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
        {
            return new IntegrationResult(false, "This integration is not available.", Missing: true);
        }

        return new IntegrationResult(false, await ReadErrorAsync(response, cancellationToken));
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
