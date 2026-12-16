using Autobots.Web.Services;

namespace Autobots.Web.Models;

/// <param name="SpaceId">The space whose overrides the page shows. Null when the account has no space.</param>
/// <param name="TestedId">The connection that the last "Test connection" action ran on.</param>
public sealed record ModelsPage(
    IReadOnlyList<ProviderInfo> Providers,
    IReadOnlyList<ModelConnectionInfo> Connections,
    IReadOnlyList<RoleInfo> AccountRoles,
    Guid? SpaceId,
    string? SpaceName,
    IReadOnlyList<RoleInfo> SpaceOverrides,
    Guid? TestedId = null,
    ModelTestResult? Tested = null,
    string? Error = null,
    Guid AccountId = default,
    ModelOAuthSessionInfo? OAuthSession = null)
{
    public static readonly IReadOnlyList<(string Id, string Label)> Roles =
        [("main", "Main"), ("approval", "Approval"), ("computer-use", "Computer use")];
}
