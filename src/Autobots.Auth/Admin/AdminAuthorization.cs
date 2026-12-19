using System.Security.Claims;
using Autobots.Data.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Auth.Admin;

public static class AdminPolicies
{
    /// <summary>The signed-in account is an admin of the install.</summary>
    public const string Install = "install-admin";
}

public sealed class InstallAdminRequirement : IAuthorizationRequirement;

/// <summary>Reads the admin flag from the database on each request, so a removed admin loses access at once.</summary>
internal sealed class InstallAdminHandler(AutobotsDbContext db) : AuthorizationHandler<InstallAdminRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, InstallAdminRequirement requirement)
    {
        if (Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var accountId)
            && await db.Users.AnyAsync(a => a.Id == accountId && a.IsAdmin))
        {
            context.Succeed(requirement);
        }
    }
}
