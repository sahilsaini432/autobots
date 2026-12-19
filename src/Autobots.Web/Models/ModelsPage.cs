using Autobots.Web.Services;

namespace Autobots.Web.Models;

/// <param name="SpaceId">The space whose overrides the page shows. Null when the account has no space.</param>
public sealed record ModelsPage(
    IReadOnlyList<ProviderInfo> Providers,
    IReadOnlyList<ModelConnectionInfo> Connections,
    IReadOnlyList<RoleInfo> AccountRoles,
    Guid? SpaceId,
    string? SpaceName,
    IReadOnlyList<RoleInfo> SpaceOverrides,
    string? Error = null)
{
    public static readonly IReadOnlyList<(string Id, string Label)> Roles =
        [("main", "Main model"), ("approval", "Approval model"), ("computer-use", "Computer-use model")];

    public string ProviderLabel(string kind) => Providers.FirstOrDefault(p => p.Id == kind)?.Label ?? kind;
}

/// <summary>The page that connects one provider: a sign-in, or an address and a key.</summary>
/// <param name="Name">What the form shows in the name field.</param>
public sealed record ModelProviderPage(
    ProviderInfo Provider,
    Guid AccountId,
    string Name,
    string? BaseUrl,
    string? Model,
    string? Error = null,
    ModelOAuthSessionInfo? OAuthSession = null);

/// <summary>The page of one connection.</summary>
public sealed record ModelConnectionPage(
    ModelConnectionInfo Connection,
    string ProviderLabel,
    ModelTestResult? Tested = null,
    string? Error = null);
