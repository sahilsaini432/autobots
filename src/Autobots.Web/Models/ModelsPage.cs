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
    public static readonly IReadOnlyList<(string Id, string Label, string Hint)> Roles =
    [
        ("main", "Main model", "Writes the replies of your bots and does their work. Bots need this model to run."),
        ("approval", "Approval model", "Approves or denies tools that ask first. With none, you decide."),
        ("computer-use", "Computer-use model", "Clicks and types on the screen of the computer. With none, the main model does it."),
    ];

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
