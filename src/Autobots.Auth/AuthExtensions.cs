using Autobots.Auth.ApiKeys;
using Autobots.Auth.Passkeys;
using Autobots.Auth.Admin;
using Autobots.Auth.Spaces;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Autobots.Auth;

public static class AuthExtensions
{
    private const string RequestScheme = "Autobots";

    /// <summary>Adds Identity on the Autobots schema: cookie session for the web, bearer token for API clients.</summary>
    public static IServiceCollection AddAutobotsAuth(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddAuthentication(RequestScheme)
            .AddPolicyScheme(RequestScheme, null, options => options.ForwardDefaultSelector = context =>
            {
                // An API key and a bearer token both use the Authorization header. A key starts with a fixed text.
                if (ApiKeyAuthenticationHandler.ReadSecret(context.Request) is not null)
                {
                    return ApiKeyAuthenticationHandler.SchemeName;
                }

                return context.Request.Headers.Authorization.Count > 0 ? IdentityConstants.BearerScheme : IdentityConstants.ApplicationScheme;
            })
            .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(ApiKeyAuthenticationHandler.SchemeName, null)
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
        services.Configure<AuthenticationOptions>(options =>
        {
            options.DefaultScheme = RequestScheme;
            options.DefaultAuthenticateScheme = RequestScheme;
            options.DefaultChallengeScheme = RequestScheme;
        });
        services.AddAuthorization(options =>
        {
            options.AddPolicy(SpacePolicies.Member, p => p.RequireAuthenticatedUser().AddRequirements(new SpaceRoleRequirement(SpaceRoles.Member)));
            options.AddPolicy(SpacePolicies.Admin, p => p.RequireAuthenticatedUser().AddRequirements(new SpaceRoleRequirement(SpaceRoles.Admin)));
            options.AddPolicy(SpacePolicies.Owner, p => p.RequireAuthenticatedUser().AddRequirements(new SpaceRoleRequirement(SpaceRoles.Owner)));
            options.AddPolicy(AdminPolicies.Install, p => p.RequireAuthenticatedUser().AddRequirements(new InstallAdminRequirement()));
        });
        services.AddScoped<IAuthorizationHandler, SpaceRoleHandler>();
        services.AddScoped<IAuthorizationHandler, InstallAdminHandler>();
        services.AddScoped<SpaceService>();
        services.AddScoped<ApiKeyService>();
        services.AddIdentityCore<Account>(options =>
            {
                options.User.RequireUniqueEmail = true;
                DatabaseOptions.ConfigureIdentityStore(options.Stores);
                options.Password.RequiredLength = 8;
                options.Password.RequireNonAlphanumeric = false;
                options.Password.RequireUppercase = false;
                options.Password.RequireLowercase = false;
                options.Password.RequireDigit = false;
            })
            .AddEntityFrameworkStores<AutobotsDbContext>()
            .AddSignInManager();
        services.Configure<IdentityPasskeyOptions>(options => ConfigurePasskeys(options, configuration));
        services.AddSingleton<IEmailSender, LogEmailSender>();
        return services;
    }

    /// <summary>
    /// The browser talks to the web app, and the web app calls the API. A passkey belongs to the public site, so the
    /// API reads that site from <c>Passkeys:ServerDomain</c> and <c>Passkeys:Origins</c> (comma separated).
    /// </summary>
    private static void ConfigurePasskeys(IdentityPasskeyOptions options, IConfiguration configuration)
    {
        var domain = configuration["Passkeys:ServerDomain"];
        if (!string.IsNullOrWhiteSpace(domain))
        {
            options.ServerDomain = domain;
        }

        var origins = (configuration["Passkeys:Origins"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (origins.Length > 0)
        {
            options.ValidateOrigin = context => ValueTask.FromResult(origins.Contains(context.Origin, StringComparer.OrdinalIgnoreCase));
        }
    }

    public static IEndpointRouteBuilder MapAutobotsAuth(this IEndpointRouteBuilder app)
    {
        AuthEndpoints.Map(app);
        SpaceEndpoints.Map(app);
        ApiKeyEndpoints.Map(app);
        PasskeyEndpoints.Map(app);
        return app;
    }
}
