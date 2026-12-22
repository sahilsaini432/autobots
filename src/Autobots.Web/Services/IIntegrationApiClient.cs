namespace Autobots.Web.Services;

/// <param name="BotIds">The bots that use the integration.</param>
public sealed record IntegrationInfo(Guid Id, string Name, string Transport, string? Url, string? Command, bool Authorized, IReadOnlyList<Guid> BotIds);

/// <summary>An integration that a person can add with one click. The server sends the list, so the web holds none.</summary>
public sealed record CatalogIntegrationInfo(string Id, string Name, string Description);

/// <param name="AccessToken">A bearer token for the server. It is optional.</param>
/// <param name="AuthMode"><c>none</c>, <c>bearer</c>, <c>header</c> or <c>oauth</c>. Empty means a bearer token when there is one.</param>
/// <param name="Type"><c>mcp</c> (empty), <c>openapi</c>, <c>graphql</c> or <c>computer</c>.</param>
/// <param name="OAuthClientId">The id of an OAuth app that the person made at the server. Without it the server registers one.</param>
/// <param name="Command">For a computer server: the program that starts it.</param>
/// <param name="Args">For a computer server: the arguments of the program.</param>
/// <param name="Env">For a computer server: the environment variables of the program.</param>
public sealed record IntegrationInput(
    string? CatalogId,
    string Name,
    string Url,
    string? AccessToken,
    string? AuthMode = null,
    string? HeaderName = null,
    string? HeaderValue = null,
    string? OAuthClientId = null,
    string? OAuthClientSecret = null,
    string? Type = null,
    string? Command = null,
    IReadOnlyList<string>? Args = null,
    IReadOnlyDictionary<string, string>? Env = null);

/// <summary>The outcome of a test. <see cref="Status"/> is <c>ok</c>, <c>needs-auth</c> or <c>error</c>.</summary>
public sealed record IntegrationTestInfo(string Status, string? AuthorizationUrl, IReadOnlyList<string> Tools, string? Error);

/// <summary>The outcome of an integration call. <see cref="Missing"/> is true when the integration or the access is gone.</summary>
public sealed record IntegrationResult(bool Succeeded, string? Error, bool Missing = false);

/// <param name="AuthType"><c>none</c>, <c>bearer</c>, <c>header</c> or <c>oauth</c>. Null when the catalog does not say.</param>
public sealed record CatalogSurfaceInfo(string Kind, string Slug, string? Source, string? AuthType, string? HeaderName, string? Note);

public sealed record CatalogResultInfo(string Domain, string Name, string Description, string? PageUrl, IReadOnlyList<CatalogSurfaceInfo> Surfaces);

public sealed record GitHubImportOutcome(bool Succeeded, string? Error, string Repository = "", IReadOnlyList<string>? Skills = null, IReadOnlyList<string>? Servers = null, IReadOnlyList<string>? Skipped = null);

public sealed record CatalogSearchResult(bool Succeeded, IReadOnlyList<CatalogResultInfo> Results, string? Error);

/// <summary>The web reaches the integration API only through this interface, so tests can use a fake.</summary>
public interface IIntegrationApiClient
{
    /// <summary>Returns the integrations of a space. Returns an empty list when the API cannot answer.</summary>
    Task<IReadOnlyList<IntegrationInfo>> ListAsync(Guid spaceId, CancellationToken cancellationToken);

    Task<IReadOnlyList<CatalogIntegrationInfo>> CatalogAsync(Guid spaceId, CancellationToken cancellationToken);

    /// <summary>True when the host set up search by domain. The page shows no search before that.</summary>
    Task<bool> DomainSearchAsync(Guid spaceId, CancellationToken cancellationToken);

    Task<CatalogSearchResult> SearchCatalogAsync(Guid spaceId, string query, CancellationToken cancellationToken);

    Task<GitHubImportOutcome> ImportFromGitHubAsync(Guid spaceId, string source, CancellationToken cancellationToken);

    Task<IntegrationResult> CreateAsync(Guid spaceId, IntegrationInput input, CancellationToken cancellationToken);

    Task<IntegrationResult> DeleteAsync(Guid spaceId, Guid integrationId, CancellationToken cancellationToken);

    /// <summary>Returns null when the integration is gone.</summary>
    Task<IntegrationTestInfo?> TestAsync(Guid spaceId, Guid integrationId, CancellationToken cancellationToken);

    /// <summary>Gives the code of the OAuth server to the connection that waits for it.</summary>
    Task<IntegrationResult> CompleteOAuthAsync(Guid spaceId, Guid integrationId, string code, CancellationToken cancellationToken);

    Task<IntegrationResult> SetAttachedAsync(Guid spaceId, Guid botId, Guid integrationId, bool attached, CancellationToken cancellationToken);
}
