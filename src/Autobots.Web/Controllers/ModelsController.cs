using Autobots.Web.Models;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace Autobots.Web.Controllers;

/// <summary>The settings pages where a member connects model providers and picks a model for each role.</summary>
public sealed class ModelsController(IApiClient api, IModelApiClient models) : Controller
{
    private const string NewPrefix = "new:";

    [HttpGet("/settings/models")]
    public async Task<IActionResult> Index(CancellationToken cancellationToken) =>
        await api.GetMeAsync(cancellationToken) is null ? Redirect("/sign-in") : await IndexAsync(null, cancellationToken);

    [HttpGet("/settings/models/new/{providerId}")]
    public async Task<IActionResult> New(string providerId, CancellationToken cancellationToken) =>
        await api.GetMeAsync(cancellationToken) is { } account
            ? await ProviderAsync(providerId, account.Id, null, null, null, null, cancellationToken)
            : Redirect("/sign-in");

    [HttpPost("/settings/models/connections")]
    public async Task<IActionResult> Create(string? kind, string? baseUrl, string? apiKey, CancellationToken cancellationToken)
    {
        var account = await api.GetMeAsync(cancellationToken);
        if (account is null)
        {
            return Redirect("/sign-in");
        }

        // The form has no name field: an empty name takes the host of the address.
        var result = await models.CreateConnectionAsync(new ConnectionInput("", kind ?? "", baseUrl, apiKey, ""), cancellationToken);
        if (!result.Succeeded)
        {
            return await ProviderAsync(kind ?? "", account.Id, result.Error, null, baseUrl, null, cancellationToken);
        }

        return result.Id is { } id
            ? Redirect($"/settings/models/connections/{id}")
            : Redirect("/settings/models");
    }

    [HttpPost("/settings/models/oauth/start")]
    public async Task<IActionResult> StartOAuth(string? provider, string? enterpriseDomain, CancellationToken cancellationToken)
    {
        var account = await api.GetMeAsync(cancellationToken);
        if (account is null)
        {
            return Redirect("/sign-in");
        }

        if (string.IsNullOrWhiteSpace(provider))
        {
            return await IndexAsync("Choose a provider.", cancellationToken);
        }

        var result = await models.StartOAuthAsync(provider, enterpriseDomain?.Trim(), cancellationToken);
        return result.Succeeded && result.Session is { } session
            ? await ProviderAsync(provider, account.Id, null, session, null, null, cancellationToken)
            : await ProviderAsync(provider, account.Id, result.Error ?? "Could not start sign-in. Try again.", null, null, enterpriseDomain, cancellationToken);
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
        if (await api.GetMeAsync(cancellationToken) is null)
        {
            return Redirect("/sign-in");
        }

        if (string.IsNullOrWhiteSpace(code))
        {
            return await IndexAsync("Paste the code from the provider to finish sign-in.", cancellationToken);
        }

        var result = await models.CompleteOAuthAsync(loginId, code.Trim(), cancellationToken);
        if (!result.Succeeded || result.Status is not { } status)
        {
            return await IndexAsync(result.Error ?? "Sign-in did not complete. Start again.", cancellationToken);
        }

        return status.Connection?.Id is { } id
            ? Redirect($"/settings/models/connections/{id}")
            : Redirect("/settings/models");
    }

    [HttpGet("/settings/models/connections/{id:guid}")]
    public async Task<IActionResult> Connection(Guid id, CancellationToken cancellationToken) =>
        await api.GetMeAsync(cancellationToken) is null ? Redirect("/sign-in") : await ConnectionAsync(id, null, null, cancellationToken);

    /// <summary>Lists the models of a connection for the model list and the model picker of the page.</summary>
    [HttpGet("/settings/models/connections/{id:guid}/models")]
    public async Task<IActionResult> Models(Guid id, CancellationToken cancellationToken)
    {
        if (await api.GetMeAsync(cancellationToken) is null)
        {
            return Unauthorized();
        }

        Response.Headers.CacheControl = "no-store";
        return Json(await models.ModelsAsync(id, cancellationToken));
    }

    [HttpPost("/settings/models/connections/{id:guid}/update")]
    public async Task<IActionResult> Update(Guid id, string? name, string? defaultModelId, string? baseUrl, string? apiKey, CancellationToken cancellationToken)
    {
        if (await api.GetMeAsync(cancellationToken) is null)
        {
            return Redirect("/sign-in");
        }

        var current = (await models.ConnectionsAsync(cancellationToken)).FirstOrDefault(c => c.Id == id);
        if (current is null)
        {
            return NotFound();
        }

        // Only a provider that connects with an address takes a new address or key from the form.
        var byAddress = (await models.ProvidersAsync(cancellationToken)).Any(p => p.Id == current.Kind && p.BaseUrlRequired);
        var edited = current with { Name = name ?? "", BaseUrl = byAddress ? baseUrl : current.BaseUrl, DefaultModelId = defaultModelId };
        var result = await models.UpdateConnectionAsync(id, new ConnectionInput(name ?? "", current.Kind, edited.BaseUrl, byAddress ? apiKey : null, defaultModelId), cancellationToken);
        return result.Succeeded
            ? Redirect($"/settings/models/connections/{id}")
            : await ConnectionAsync(id, null, result.Error, cancellationToken, edited);
    }

    [HttpPost("/settings/models/connections/{id:guid}/delete")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        await models.DeleteConnectionAsync(id, cancellationToken);
        return Redirect("/settings/models");
    }

    [HttpPost("/settings/models/connections/{id:guid}/test")]
    public async Task<IActionResult> Test(Guid id, CancellationToken cancellationToken) =>
        await api.GetMeAsync(cancellationToken) is null
            ? Redirect("/sign-in")
            : await ConnectionAsync(id, await models.TestConnectionAsync(id, cancellationToken), null, cancellationToken);

    /// <summary>
    /// Saves every role of one block: <paramref name="connectionIds"/> and <paramref name="modelIds"/> are keyed by role. An empty
    /// connection clears a role. A connection of the form <c>new:{provider}</c> opens the page that connects that provider.
    /// <paramref name="scope"/> is "account" or "space". A failure shows the page again with what the person chose.
    /// </summary>
    [HttpPost("/settings/models/roles")]
    public async Task<IActionResult> SetRoles(string? scope, Dictionary<string, string?>? connectionIds, Dictionary<string, string?>? modelIds, CancellationToken cancellationToken)
    {
        if (await api.GetMeAsync(cancellationToken) is null)
        {
            return Redirect("/sign-in");
        }

        connectionIds ??= [];
        modelIds ??= [];
        if (connectionIds.Values.FirstOrDefault(c => c?.StartsWith(NewPrefix, StringComparison.Ordinal) == true) is { } add)
        {
            return Redirect($"/settings/models/new/{Uri.EscapeDataString(add[NewPrefix.Length..])}");
        }

        var spaceId = scope == "space" ? await BotSpaces.CurrentAsync(api, Request, cancellationToken) : null;
        if (scope == "space" && spaceId is null)
        {
            return Redirect("/settings/models");
        }

        var chosen = ModelsPage.Roles
            .Select(r => (Role: r.Id, Connection: Guid.TryParse(connectionIds.GetValueOrDefault(r.Id), out var id) ? id : (Guid?)null, Model: modelIds.GetValueOrDefault(r.Id)?.Trim() ?? ""))
            .ToList();
        var posted = chosen.Where(c => c.Connection is not null)
            .Select(c => new RoleInfo(c.Role, c.Connection!.Value, "", c.Model, scope ?? "account")).ToList();
        if (chosen.Any(c => c.Connection is not null && c.Model.Length == 0))
        {
            return await IndexAsync("Choose a model for each role that has a provider.", cancellationToken, scope, posted);
        }

        foreach (var (role, connection, model) in chosen)
        {
            var result = connection is { } id
                ? await models.SetRoleAsync(spaceId, role, id, model, cancellationToken)
                : await models.ClearRoleAsync(spaceId, role, cancellationToken);
            if (!result.Succeeded)
            {
                return await IndexAsync(result.Error, cancellationToken, scope, posted);
            }
        }

        return Redirect("/settings/models");
    }

    /// <param name="posted">The roles to show in place of the saved ones of <paramref name="scope"/>, after a failed save.</param>
    private async Task<IActionResult> IndexAsync(string? error, CancellationToken cancellationToken, string? scope = null, IReadOnlyList<RoleInfo>? posted = null)
    {
        Prepare();
        var spaceId = await BotSpaces.CurrentAsync(api, Request, cancellationToken);
        var space = spaceId is { } id ? (await api.GetSpacesAsync(cancellationToken)).FirstOrDefault(s => s.Id == id) : null;
        return View("Index", new ModelsPage(
            await models.ProvidersAsync(cancellationToken),
            await models.ConnectionsAsync(cancellationToken),
            posted is not null && scope != "space" ? posted : await models.AccountRolesAsync(cancellationToken),
            space?.Id,
            space?.Name,
            space is null ? [] : posted is not null && scope == "space" ? posted : (await models.SpaceRolesAsync(space.Id, cancellationToken)).Overrides,
            error));
    }

    private async Task<IActionResult> ProviderAsync(
        string providerId, Guid accountId, string? error, ModelOAuthSessionInfo? session, string? baseUrl, string? enterpriseDomain, CancellationToken cancellationToken)
    {
        if ((await models.ProvidersAsync(cancellationToken)).FirstOrDefault(p => p.Id == providerId) is not { } provider)
        {
            return NotFound();
        }

        Prepare();
        return View("Provider", new ModelProviderPage(provider, accountId, baseUrl, enterpriseDomain, error, session));
    }

    /// <param name="edited">What the person entered, to show after a failed save.</param>
    private async Task<IActionResult> ConnectionAsync(Guid id, ModelTestResult? tested, string? error, CancellationToken cancellationToken, ModelConnectionInfo? edited = null)
    {
        if ((edited ?? (await models.ConnectionsAsync(cancellationToken)).FirstOrDefault(c => c.Id == id)) is not { } connection)
        {
            return NotFound();
        }

        var provider = (await models.ProvidersAsync(cancellationToken)).FirstOrDefault(p => p.Id == connection.Kind);
        Prepare();
        return View("Connection", new ModelConnectionPage(connection, provider?.Label ?? connection.Kind, provider?.BaseUrlRequired ?? false, tested, error));
    }

    private void Prepare()
    {
        ViewData["SignedIn"] = true;
        // The page never holds a key, but keep the page out of shared caches anyway.
        Response.Headers.CacheControl = "no-store";
    }
}
