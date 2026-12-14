using Autobots.Web.Services;

namespace Autobots.Web.Tests;

/// <summary>A fake API for the web tests. It records the calls and returns the values that a test sets.</summary>
internal sealed class FakeApiClient : IApiClient
{
    public AccountInfo? Me { get; set; }

    public IReadOnlyList<SpaceInfo> Spaces { get; set; } = [];

    public AuthResult SignInResult { get; set; } = new(true, null, ["fake-session=1; path=/; httponly"]);

    public AuthResult SignUpResult { get; set; } = new(true, null, []);

    public List<string> Calls { get; } = [];

    public Task<AccountInfo?> GetMeAsync(CancellationToken cancellationToken) => Task.FromResult(Me);

    public Task<IReadOnlyList<SpaceInfo>> GetSpacesAsync(CancellationToken cancellationToken) => Task.FromResult(Spaces);

    public Task<AuthResult> SignUpAsync(string email, string password, string name, CancellationToken cancellationToken)
    {
        Calls.Add($"sign-up {email}");
        return Task.FromResult(SignUpResult);
    }

    public Task<AuthResult> SignInAsync(string email, string password, CancellationToken cancellationToken)
    {
        Calls.Add($"sign-in {email}");
        return Task.FromResult(SignInResult);
    }

    public Task<AuthResult> SignOutAsync(CancellationToken cancellationToken)
    {
        Calls.Add("sign-out");
        return Task.FromResult(new AuthResult(true, null, ["fake-session=; expires=Thu, 01 Jan 1970 00:00:00 GMT; path=/"]));
    }
}
