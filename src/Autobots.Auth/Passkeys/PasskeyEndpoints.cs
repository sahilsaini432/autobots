using Autobots.Serialization;
using System.Security.Claims;
using Newtonsoft.Json.Linq;
using Autobots.Data.Entities;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;

namespace Autobots.Auth.Passkeys;

internal static class PasskeyEndpoints
{
    /// <param name="Credential">The JSON that the browser returns from <c>navigator.credentials.create</c> or <c>get</c>.</param>
    public sealed record CredentialRequest(JToken Credential, string? Name = null);

    public sealed record PasskeyInfo(string Id, string Name, DateTimeOffset CreatedAt);

    public static void Map(IEndpointRouteBuilder app)
    {
        var passkeys = app.MapGroup("/api/passkeys");
        passkeys.MapPost("/request-options", RequestOptions);
        passkeys.MapPost("/sign-in", SignInWithPasskey);
        passkeys.MapGet("/", List).RequireAuthorization();
        passkeys.MapPost("/creation-options", CreationOptions).RequireAuthorization();
        passkeys.MapPost("/", Register).RequireAuthorization();
        passkeys.MapDelete("/{id}", Remove).RequireAuthorization();
    }

    private static async Task<IResult> CreationOptions(ClaimsPrincipal principal, UserManager<Account> users, SignInManager<Account> signIn)
    {
        var account = await users.GetUserAsync(principal);
        if (account is null)
        {
            return Results.Unauthorized();
        }

        var name = account.Email ?? account.UserName ?? account.Id.ToString();
        var options = await signIn.MakePasskeyCreationOptionsAsync(new PasskeyUserEntity
        {
            Id = account.Id.ToString(),
            Name = name,
            DisplayName = string.IsNullOrWhiteSpace(account.Name) ? name : account.Name,
        });
        return Results.Content(options, "application/json");
    }

    private static async Task<IResult> Register(Body<CredentialRequest> request, ClaimsPrincipal principal, UserManager<Account> users, SignInManager<Account> signIn)
    {
        var account = await users.GetUserAsync(principal);
        if (account is null)
        {
            return Results.Unauthorized();
        }

        var attestation = await signIn.PerformPasskeyAttestationAsync(request.Value.Credential.ToString(Newtonsoft.Json.Formatting.None));
        if (!attestation.Succeeded)
        {
            return Reply.BadRequest(new { error = "The passkey could not be verified." });
        }

        var name = request.Value.Name?.Trim();
        attestation.Passkey.Name = string.IsNullOrEmpty(name) ? "Passkey" : name[..Math.Min(name.Length, 100)];
        var saved = await users.AddOrUpdatePasskeyAsync(account, attestation.Passkey);
        return saved.Succeeded
            ? Reply.Created("/api/passkeys", new PasskeyInfo(Convert.ToBase64String(attestation.Passkey.CredentialId), attestation.Passkey.Name, attestation.Passkey.CreatedAt))
            : Reply.BadRequest(new { error = "The passkey could not be saved." });
    }

    private static async Task<IResult> List(ClaimsPrincipal principal, UserManager<Account> users)
    {
        var account = await users.GetUserAsync(principal);
        if (account is null)
        {
            return Results.Unauthorized();
        }

        var passkeys = await users.GetPasskeysAsync(account);
        return Reply.Ok(passkeys.OrderBy(p => p.CreatedAt)
            .Select(p => new PasskeyInfo(Convert.ToBase64String(p.CredentialId), p.Name ?? "Passkey", p.CreatedAt)));
    }

    private static async Task<IResult> Remove(string id, ClaimsPrincipal principal, UserManager<Account> users)
    {
        var account = await users.GetUserAsync(principal);
        if (account is null)
        {
            return Results.Unauthorized();
        }

        byte[] credentialId;
        try
        {
            credentialId = Convert.FromBase64String(Uri.UnescapeDataString(id));
        }
        catch (FormatException)
        {
            return Reply.NotFound(new { error = "The passkey does not exist." });
        }

        if (await users.GetPasskeyAsync(account, credentialId) is null)
        {
            return Reply.NotFound(new { error = "The passkey does not exist." });
        }

        var removed = await users.RemovePasskeyAsync(account, credentialId);
        return removed.Succeeded ? Results.NoContent() : Reply.BadRequest(new { error = "The passkey could not be removed." });
    }

    /// <summary>Starts a sign-in. Without an email, the browser offers any passkey that it holds for this site.</summary>
    private static async Task<IResult> RequestOptions(SignInManager<Account> signIn)
    {
        var options = await signIn.MakePasskeyRequestOptionsAsync(user: null);
        return Results.Content(options, "application/json");
    }

    private static async Task<IResult> SignInWithPasskey(Body<CredentialRequest> request, SignInManager<Account> signIn)
    {
        var result = await signIn.PasskeySignInAsync(request.Value.Credential.ToString(Newtonsoft.Json.Formatting.None));
        return result.Succeeded ? Results.NoContent() : Results.Unauthorized();
    }
}
