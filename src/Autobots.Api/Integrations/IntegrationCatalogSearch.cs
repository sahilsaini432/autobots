using System.Text.Json;
using Autobots.Agent.Integrations;
using Autobots.Auth;

namespace Autobots.Api.Integrations;

/// <param name="Type"><c>none</c>, <c>bearer</c>, <c>header</c> or <c>oauth</c>: the auth mode that the add form preselects.</param>
public sealed record CatalogAuthDto(string Type, string? HeaderName, string? Note);

/// <param name="Kind"><c>mcp</c>, <c>openapi</c> or <c>graphql</c>.</param>
/// <param name="Source">The address of the server or of the spec.</param>
public sealed record CatalogSurfaceDto(string Kind, string Slug, string? Source, CatalogAuthDto? Auth);

public sealed record CatalogResultDto(string Domain, string Name, string Description, string? PageUrl, IReadOnlyList<CatalogSurfaceDto> Surfaces);

public sealed record IntegrationCapabilities(bool DomainSearch);

/// <summary>
/// Looks up the integrations of a domain at the catalog that the host names in <c>Mcp:CatalogUrl</c>. Search is off until the host sets it.
/// </summary>
internal sealed class IntegrationCatalogSearch(IHttpClientFactory http, McpOptions options)
{
    public const string HttpClientName = "integration-catalog";
    private const int Limit = 8;
    private const int SurfaceLimit = 24;
    private const int MaxBytes = 1_000_000;

    public bool Enabled => Uri.TryCreate(options.CatalogUrl, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    public async Task<IReadOnlyList<CatalogResultDto>> SearchAsync(string? query, CancellationToken ct)
    {
        if (!Enabled)
        {
            throw new NotFoundException("Search by domain is not set up on this server.");
        }

        var text = query?.Trim() ?? "";
        if (text.Length is < 2 or > 253)
        {
            throw new InvalidRequestException("Enter a domain of 2 to 253 characters.");
        }

        var baseUri = new Uri(options.CatalogUrl!.TrimEnd('/') + "/");
        var url = new Uri(baseUri, $"api/search?q={Uri.EscapeDataString(text)}&limit={Limit}");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            // The host names the catalog and can name a mirror on a private network. A redirect could lead elsewhere, so none is followed.
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Accept.ParseAdd("application/json");
            using var response = await http.CreateClient(HttpClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                throw Unavailable();
            }

            await response.Content.LoadIntoBufferAsync(MaxBytes, timeout.Token);
            using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(timeout.Token), cancellationToken: timeout.Token);
            if (!document.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
            {
                throw Unavailable();
            }

            return [.. results.EnumerateArray().Take(Limit).Select(Result).OfType<CatalogResultDto>()];
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or InvalidOperationException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw Unavailable();
        }
    }

    private static CatalogResultDto? Result(JsonElement item)
    {
        if (Text(item, "domain", 253) is not { } domain)
        {
            return null;
        }

        var surfaces = item.TryGetProperty("surfaces", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Take(SurfaceLimit).Select(Surface).OfType<CatalogSurfaceDto>().ToList()
            : [];
        return new(domain, Text(item, "name", 120) ?? domain, Text(item, "description", 500) ?? "", HttpUrl(item, "url"), surfaces);
    }

    private static CatalogSurfaceDto? Surface(JsonElement item)
    {
        var kind = Text(item, "kind", 20);
        if (kind is not ("mcp" or "openapi" or "graphql") || Text(item, "slug", 120) is not { } slug)
        {
            return null;
        }

        var source = HttpUrl(item, "url");
        return new(kind, slug, source, Auth(item, kind == "mcp" && source?.StartsWith("https://", StringComparison.Ordinal) == true));
    }

    /// <summary>Only a server that can sign in reports OAuth. Any other OAuth surface takes a token.</summary>
    private static CatalogAuthDto? Auth(JsonElement item, bool canSignIn)
    {
        if (!item.TryGetProperty("auth", out var auth) || auth.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var kind = Text(auth, "kind", 40)?.ToLowerInvariant();
        var note = Text(auth, "note", 500);
        if (kind == "none")
        {
            return new("none", null, note);
        }

        var oauth = kind is "oauth" or "oauth2";
        if (oauth && canSignIn)
        {
            return new("oauth", null, note);
        }

        var header = Text(auth, "header", 200);
        var name = header?.Split(':', 2)[0].Trim();
        if (string.Equals(name, "authorization", StringComparison.OrdinalIgnoreCase) && header!.Contains("bearer", StringComparison.OrdinalIgnoreCase))
        {
            return new("bearer", null, note);
        }

        if (!string.IsNullOrEmpty(name))
        {
            return new("header", name, note);
        }

        return oauth || kind is "bearer" or "token" or "mixed" || note is not null ? new("bearer", null, note) : null;
    }

    private static string? Text(JsonElement item, string name, int limit)
    {
        if (!item.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var text = value.GetString()!.Trim();
        return text.Length == 0 ? null : text[..Math.Min(text.Length, limit)];
    }

    private static string? HttpUrl(JsonElement item, string name) =>
        Text(item, name, 2048) is { } text && Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri.AbsoluteUri : null;

    private static ServiceUnavailableException Unavailable() => new ServiceUnavailableException("Search by domain did not answer. Try again later.");
}
