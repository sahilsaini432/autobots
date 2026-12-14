using Autobots.Auth.Spaces;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Autobots.Auth;

public static class AuthExtensions
{
    /// <summary>Adds Identity on the Autobots schema: cookie session for the web, bearer token for API clients.</summary>
    public static IServiceCollection AddAutobotsAuth(this IServiceCollection services)
    {
        services.AddAuthentication(IdentityConstants.BearerScheme)
            .AddBearerToken(IdentityConstants.BearerScheme)
            .AddIdentityCookies(options => options.ApplicationCookie?.Configure(c =>
            {
                // An API client gets 401 or 403, never a redirect to a sign-in page.
                c.Events.OnRedirectToLogin = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                };
                c.Events.OnRedirectToAccessDenied = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                };
            }));
        services.AddAuthorization(options =>
        {
            options.AddPolicy(SpacePolicies.Member, p => p.RequireAuthenticatedUser().AddRequirements(new SpaceRoleRequirement(SpaceRoles.Member)));
            options.AddPolicy(SpacePolicies.Admin, p => p.RequireAuthenticatedUser().AddRequirements(new SpaceRoleRequirement(SpaceRoles.Admin)));
            options.AddPolicy(SpacePolicies.Owner, p => p.RequireAuthenticatedUser().AddRequirements(new SpaceRoleRequirement(SpaceRoles.Owner)));
        });
        services.AddScoped<IAuthorizationHandler, SpaceRoleHandler>();
        services.AddScoped<SpaceService>();
        services.AddIdentityCore<Account>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.Password.RequiredLength = 8;
                options.Password.RequireNonAlphanumeric = false;
                options.Password.RequireUppercase = false;
                options.Password.RequireLowercase = false;
                options.Password.RequireDigit = false;
            })
            .AddEntityFrameworkStores<AutobotsDbContext>()
            .AddSignInManager();
        services.AddSingleton<IEmailSender, LogEmailSender>();
        return services;
    }

    public static IEndpointRouteBuilder MapAutobotsAuth(this IEndpointRouteBuilder app)
    {
        AuthEndpoints.Map(app);
        SpaceEndpoints.Map(app);
        return app;
    }
}
