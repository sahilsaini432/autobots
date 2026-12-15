namespace Autobots.Web.Services;

/// <param name="Prefix">The first characters of the secret. Never the whole secret.</param>
public sealed record ApiKeyItem(Guid Id, string Name, string Prefix, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt, DateTimeOffset? RevokedAt);

/// <param name="Secret">The full secret. The API returns it only once, at creation.</param>
public sealed record NewApiKey(Guid Id, string Name, string Secret);

/// <param name="Id">The credential id. The page sends it back to remove the passkey. It is never shown.</param>
public sealed record PasskeyItem(string Id, string Name, DateTimeOffset CreatedAt);

/// <summary>An API answer that the web passes to the browser as it is. The browser needs the status, the body and the cookies.</summary>
public sealed record ProxyResult(int Status, string Body, IReadOnlyList<string> SetCookies);

/// <summary>Account security calls: API keys and passkeys. The web reaches the API only through this interface, so tests can use a fake.</summary>
public interface ISecurityApi
{
    Task<IReadOnlyList<ApiKeyItem>> ListApiKeysAsync(CancellationToken cancellationToken);

    /// <summary>Returns the new key, or null when the API refuses the name.</summary>
    Task<NewApiKey?> CreateApiKeyAsync(string name, CancellationToken cancellationToken);

    Task RevokeApiKeyAsync(Guid id, CancellationToken cancellationToken);

    Task<IReadOnlyList<PasskeyItem>> ListPasskeysAsync(CancellationToken cancellationToken);

    Task RemovePasskeyAsync(string id, CancellationToken cancellationToken);

    /// <summary>Starts a passkey registration. The body is the options JSON for the browser.</summary>
    Task<ProxyResult> PasskeyCreationOptionsAsync(CancellationToken cancellationToken);

    /// <param name="credentialJson">The JSON that the browser made for the new passkey.</param>
    Task<ProxyResult> RegisterPasskeyAsync(string credentialJson, string? name, CancellationToken cancellationToken);

    /// <summary>Starts a passkey sign-in. The result carries a state cookie that the browser must send back.</summary>
    Task<ProxyResult> PasskeyRequestOptionsAsync(CancellationToken cancellationToken);

    Task<ProxyResult> PasskeySignInAsync(string credentialJson, CancellationToken cancellationToken);
}
