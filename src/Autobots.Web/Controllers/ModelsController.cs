using Autobots.Web.Models;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace Autobots.Web.Controllers;

/// <summary>The page where a member connects model providers and picks a model for each role.</summary>
public sealed class ModelsController(IApiClient api, IModelApiClient models) : Controller
{
    [HttpGet("/settings/models")]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        var account = await api.GetMeAsync(cancellationToken);
        return account is null
            ? Redirect("/sign-in")
            : await PageAsync(null, null, null, account.Id, cancellationToken);
    }

    [HttpPost("/settings/models/connections")]
    public async Task<IActionResult> Create(string? name, string? kind, string? baseUrl, string? apiKey, string? defaultModelId, CancellationToken cancellationToken)
    {
        var account = await api.GetMeAsync(cancellationToken);
        if (account is null)
        {
            return Redirect("/sign-in");
        }

        var result = await models.CreateConnectionAsync(new ConnectionInput(name ?? "", kind ?? "", baseUrl, apiKey, defaultModelId), cancellationToken);
        return result.Succeeded ? Redirect("/settings/models") : await PageAsync(null, null, result.Error, account.Id, cancellationToken);
    }

    [HttpPost("/settings/models/oauth/start")]
    public async Task<IActionResult> StartOAuth(string? provider, string? name, string? defaultModelId, CancellationToken cancellationToken)
    {
        var account = await api.GetMeAsync(cancellationToken);
        if (account is null)
        {
            return Redirect("/sign-in");
        }

        if (string.IsNullOrWhiteSpace(provider) || string.IsNullOrWhiteSpace(name) || name.Trim().Length > 80)
        {
            return await PageAsync(null, null, "Choose a provider and enter a connection name of up to 80 characters.", account.Id, cancellationToken);
        }

        var result = await models.StartOAuthAsync(provider, name.Trim(), defaultModelId, cancellationToken);
        return result.Succeeded && result.Session is { } session
            ? await PageAsync(null, null, null, account.Id, cancellationToken, session)
            : await PageAsync(null, null, result.Error ?? "Could not start sign-in. Try again.", account.Id, cancellationToken);
    }

    [HttpGet("/settings/models/oauth/{loginId:guid}/status")]
    public async Task<IActionResult> OAuthStatus(Guid loginId, CancellationToken cancellationToken)
    {
        if (await api.GetMeAsync(cancellationToken) is null)
        {
            return Unauthorized();
        }

        Response.Headers.CacheControl = "no-store";
        var result = await models.OAuthStatusAsync(loginId, cancellationToken);
        return result.Succeeded && result.Status is { } status
            ? Json(status)
            : StatusCode(StatusCodes.Status502BadGateway, new { error = result.Error ?? "Could not check sign-in. Try again." });
    }

    [HttpPost("/settings/models/oauth/{loginId:guid}/complete")]
    public async Task<IActionResult> CompleteOAuth(Guid loginId, string? code, CancellationToken cancellationToken)
    {
        var account = await api.GetMeAsync(cancellationToken);
        if (account is null)
        {
            return Redirect("/sign-in");
        }

        if (string.IsNullOrWhiteSpace(code))
        {
            return await PageAsync(null, null, "Paste the code from the provider to finish sign-in.", account.Id, cancellationToken);
        }

        var result = await models.CompleteOAuthAsync(loginId, code.Trim(), cancellationToken);
        return result.Succeeded
            ? Redirect("/settings/models")
            : await PageAsync(null, null, result.Error ?? "Sign-in did not complete. Start again.", account.Id, cancellationToken);
    }

    [HttpPost("/settings/models/connections/{id:guid}/delete")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        await models.DeleteConnectionAsync(id, cancellationToken);
        return Redirect("/settings/models");
    }

    [HttpPost("/settings/models/connections/{id:guid}/test")]
    public async Task<IActionResult> Test(Guid id, CancellationToken cancellationToken)
    {
        var account = await api.GetMeAsync(cancellationToken);
        if (account is null)
        {
            return Redirect("/sign-in");
        }

        return await PageAsync(id, await models.TestConnectionAsync(id, cancellationToken), null, account.Id, cancellationToken);
    }

    /// <summary>Sets or clears one role. An empty connection clears it. <paramref name="scope"/> is "account" or "space".</summary>
    [HttpPost("/settings/models/roles")]
    public async Task<IActionResult> SetRole(string? scope, string? role, Guid? connectionId, string? modelId, CancellationToken cancellationToken)
    {
        var account = await api.GetMeAsync(cancellationToken);
        if (account is null)
        {
            return Redirect("/sign-in");
        }

        var spaceId = scope == "space" ? await BotSpaces.CurrentAsync(api, Request, cancellationToken) : null;
        if (scope == "space" && spaceId is null)
        {
            return Redirect("/settings/models");
        }

        if (connectionId is not null && string.IsNullOrWhiteSpace(modelId))
        {
            return await PageAsync(null, null, "Enter a model for this role.", account.Id, cancellationToken);
        }

        var result = connectionId is { } connection && !string.IsNullOrWhiteSpace(modelId)
            ? await models.SetRoleAsync(spaceId, role ?? "", connection, modelId.Trim(), cancellationToken)
            : await models.ClearRoleAsync(spaceId, role ?? "", cancellationToken);
        return result.Succeeded ? Redirect("/settings/models") : await PageAsync(null, null, result.Error, account.Id, cancellationToken);
    }

    private async Task<IActionResult> PageAsync(
        Guid? testedId,
        ModelTestResult? tested,
        string? error,
        Guid accountId,
        CancellationToken cancellationToken,
        ModelOAuthSessionInfo? oauthSession = null)
    {
        ViewData["SignedIn"] = true;
        // The page never holds a key, but keep the page out of shared caches anyway.
        Response.Headers.CacheControl = "no-store";
        var spaceId = await BotSpaces.CurrentAsync(api, Request, cancellationToken);
        var space = spaceId is { } id ? (await api.GetSpacesAsync(cancellationToken)).FirstOrDefault(s => s.Id == id) : null;
        var page = new ModelsPage(
            await models.ProvidersAsync(cancellationToken),
            await models.ConnectionsAsync(cancellationToken),
            await models.AccountRolesAsync(cancellationToken),
            space?.Id,
            space?.Name,
            space is null ? [] : (await models.SpaceRolesAsync(space.Id, cancellationToken)).Overrides,
            testedId,
            tested,
            error,
            accountId,
            oauthSession);
        return View("Index", page);
    }
}
