using System.Security.Claims;
using Autobots.Data.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Auth.Spaces;

public static class SpacePolicies
{
    public const string Member = "space-member";
    public const string Admin = "space-admin";
    public const string Owner = "space-owner";
}

/// <summary>The signed-in account must hold at least this role in the space named by the <c>id</c> route value.</summary>
public sealed class SpaceRoleRequirement(string minimumRole) : IAuthorizationRequirement
{
    public string MinimumRole { get; } = minimumRole;
}

internal sealed class SpaceRoleHandler(AutobotsDbContext db) : AuthorizationHandler<SpaceRoleRequirement, HttpContext>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, SpaceRoleRequirement requirement, HttpContext http)
    {
        if (!Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var accountId)
            || !Guid.TryParse(http.Request.RouteValues["id"]?.ToString(), out var spaceId))
        {
            return;
        }

        var role = await db.SpaceMembers
            .Where(m => m.SpaceId == spaceId && m.AccountId == accountId)
            .Select(m => m.Role)
            .FirstOrDefaultAsync(http.RequestAborted);
        if (SpaceRoles.Rank(role) >= SpaceRoles.Rank(requirement.MinimumRole))
        {
            context.Succeed(requirement);
        }
    }
}
