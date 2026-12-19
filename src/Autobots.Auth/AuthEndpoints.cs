using Autobots.Serialization;
using System.Security.Claims;
using Autobots.Auth.Spaces;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Auth;

internal static class AuthEndpoints
{
    public sealed record SignUpRequest(string? Email, string? Password, string? Name);

    /// <param name="UseCookies">True for the web: set the session cookie. False for CLI and API clients: return a bearer token.</param>
    public sealed record SignInRequest(string? Email, string? Password, bool UseCookies = false);

    public sealed record MeResponse(Guid Id, string? Email, string Name, bool IsAdmin, string TimeZone);

    public static void Map(IEndpointRouteBuilder app)
    {
        var auth = app.MapGroup("/api/auth");
        auth.MapPost("/sign-up", SignUp);
        auth.MapPost("/sign-in", SignIn);
        auth.MapPost("/sign-out", SignOut).RequireAuthorization();
        app.MapGet("/api/me", Me).RequireAuthorization();
    }

    private static async Task<IResult> SignUp(Body<SignUpRequest> request, UserManager<Account> users, SpaceService spaces, IEmailSender email, AutobotsDbContext db, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Value.Email) || string.IsNullOrEmpty(request.Value.Password))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["email"] = ["Email and password are required."] });
        }

        var account = new Account { Email = request.Value.Email.Trim(), UserName = request.Value.Email.Trim(), Name = request.Value.Name?.Trim() ?? "" };
        // Identity saves the account with every tracked change, so the account and its personal space are saved together or not at all.
        spaces.AddPersonalSpace(account);
        var result = await users.CreateAsync(account, request.Value.Password);
        if (result.Succeeded)
        {
            // The first account of an install becomes its admin.
            await FirstAdmin.ClaimAsync(db, cancellationToken);
            account.IsAdmin = await db.Users.Where(a => a.Id == account.Id).Select(a => a.IsAdmin).FirstAsync(cancellationToken);
            await email.SendAsync(account.Email, EmailCopyKeys.Welcome, cancellationToken);
            return Reply.Created("/api/me", new MeResponse(account.Id, account.Email, account.Name, account.IsAdmin, account.TimeZone));
        }

        var duplicate = result.Errors.Any(e => e.Code is "DuplicateEmail" or "DuplicateUserName");
        if (duplicate)
        {
            return Reply.Conflict(new { error = "An account with this email exists." });
        }

        return Results.ValidationProblem(result.Errors.GroupBy(e => e.Code).ToDictionary(g => g.Key, g => g.Select(e => e.Description).ToArray()));
    }

    private static async Task<IResult> SignIn(Body<SignInRequest> request, UserManager<Account> users, SignInManager<Account> signIn)
    {
        var account = string.IsNullOrWhiteSpace(request.Value.Email) ? null : await users.FindByEmailAsync(request.Value.Email.Trim());
        // One answer for an unknown email and a wrong password, so the API does not reveal which accounts exist.
        if (account is null || string.IsNullOrEmpty(request.Value.Password) || !await users.CheckPasswordAsync(account, request.Value.Password))
        {
            return Results.Unauthorized();
        }

        if (request.Value.UseCookies)
        {
            await signIn.SignInAsync(account, isPersistent: true, IdentityConstants.ApplicationScheme);
            return Results.NoContent();
        }

        var principal = await signIn.CreateUserPrincipalAsync(account);
        return Results.SignIn(principal, authenticationScheme: IdentityConstants.BearerScheme);
    }

    private static async Task<IResult> SignOut(SignInManager<Account> signIn)
    {
        await signIn.SignOutAsync();
        return Results.NoContent();
    }

    private static async Task<IResult> Me(ClaimsPrincipal principal, UserManager<Account> users)
    {
        var account = await users.GetUserAsync(principal);
        return account is null
            ? Results.Unauthorized()
            : Reply.Ok(new MeResponse(account.Id, account.Email, account.Name, account.IsAdmin, account.TimeZone));
    }
}
