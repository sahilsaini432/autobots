using Autobots.Web.Services;

namespace Autobots.Web.Tests;

/// <summary>A fake for the security calls. It records the calls and returns the values that a test sets.</summary>
internal sealed class FakeSecurityApi : ISecurityApi
{
    public IReadOnlyList<ApiKeyItem> Keys { get; set; } = [];

    public IReadOnlyList<PasskeyItem> Passkeys { get; set; } = [];

    public NewApiKey? Created { get; set; }

    public ProxyResult SignInResult { get; set; } = new(204, "", ["fake-session=1; path=/; httponly"]);

    public List<string> Calls { get; } = [];

    public Task<IReadOnlyList<ApiKeyItem>> ListApiKeysAsync(CancellationToken cancellationToken) => Task.FromResult(Keys);

    public Task<NewApiKey?> CreateApiKeyAsync(string name, CancellationToken cancellationToken)
    {
        Calls.Add($"create-key {name}");
        return Task.FromResult(Created);
    }

    public Task RevokeApiKeyAsync(Guid id, CancellationToken cancellationToken)
    {
        Calls.Add($"revoke-key {id}");
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<PasskeyItem>> ListPasskeysAsync(CancellationToken cancellationToken) => Task.FromResult(Passkeys);

    public Task RemovePasskeyAsync(string id, CancellationToken cancellationToken)
    {
        Calls.Add($"remove-passkey {id}");
        return Task.CompletedTask;
    }

    public Task<ProxyResult> PasskeyCreationOptionsAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new ProxyResult(200, """{"challenge":"abc"}""", []));

    public Task<ProxyResult> RegisterPasskeyAsync(string credentialJson, string? name, CancellationToken cancellationToken)
    {
        Calls.Add($"register-passkey {name}");
        return Task.FromResult(new ProxyResult(201, "{}", []));
    }

    public Task<ProxyResult> PasskeyRequestOptionsAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new ProxyResult(200, """{"challenge":"xyz"}""", ["fake-state=1; path=/"]));

    public Task<ProxyResult> PasskeySignInAsync(string credentialJson, CancellationToken cancellationToken)
    {
        Calls.Add("passkey-sign-in");
        return Task.FromResult(SignInResult);
    }
}
