namespace Autobots.Web.Services;

/// <param name="IsAdmin">The account is an admin of the install.</param>
public sealed record AccountInfo(Guid Id, string? Email, string Name, bool IsAdmin = false);

/// <param name="Kind">"personal" or "team".</param>
/// <param name="Role">"owner", "admin" or "member".</param>
public sealed record SpaceInfo(Guid Id, string Name, string Kind, string Role);

/// <param name="SetCookies">Raw Set-Cookie values from the API. The web passes them to the browser.</param>
public sealed record AuthResult(bool Succeeded, string? Error, IReadOnlyList<string> SetCookies);

/// <summary>The web reaches the API only through this interface, so tests can use a fake.</summary>
public interface IApiClient
{
    /// <summary>Returns the signed-in account, or null when there is no valid session.</summary>
    Task<AccountInfo?> GetMeAsync(CancellationToken cancellationToken);

    /// <summary>Returns the spaces of the signed-in account. Returns an empty list when the API cannot answer.</summary>
    Task<IReadOnlyList<SpaceInfo>> GetSpacesAsync(CancellationToken cancellationToken);

    Task<AuthResult> SignUpAsync(string email, string password, string name, CancellationToken cancellationToken);

    Task<AuthResult> SignInAsync(string email, string password, CancellationToken cancellationToken);

    Task<AuthResult> SignOutAsync(CancellationToken cancellationToken);
}
