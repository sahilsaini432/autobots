using Autobots.Web.Models;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace Autobots.Web.Controllers;

/// <summary>The page where a member connects model providers and picks a model for each role.</summary>
public sealed class ModelsController(IApiClient api, IModelApiClient models) : Controller
{
    [HttpGet("/settings/models")]
    public async Task<IActionResult> Index(CancellationToken cancellationToken) =>
        await api.GetMeAsync(cancellationToken) is null ? Redirect("/sign-in") : await PageAsync(null, null, null, cancellationToken);

    [HttpPost("/settings/models/connections")]
    public async Task<IActionResult> Create(string? name, string? kind, string? baseUrl, string? apiKey, string? defaultModelId, CancellationToken cancellationToken)
    {
        if (await api.GetMeAsync(cancellationToken) is null)
        {
            return Redirect("/sign-in");
        }

        var result = await models.CreateConnectionAsync(new ConnectionInput(name ?? "", kind ?? "", baseUrl, apiKey, defaultModelId), cancellationToken);
        return result.Succeeded ? Redirect("/settings/models") : await PageAsync(null, null, result.Error, cancellationToken);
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
        if (await api.GetMeAsync(cancellationToken) is null)
        {
            return Redirect("/sign-in");
        }

        return await PageAsync(id, await models.TestConnectionAsync(id, cancellationToken), null, cancellationToken);
    }

    /// <summary>Sets or clears one role. An empty connection clears it. <paramref name="scope"/> is "account" or "space".</summary>
    [HttpPost("/settings/models/roles")]
    public async Task<IActionResult> SetRole(string? scope, string? role, Guid? connectionId, string? modelId, CancellationToken cancellationToken)
    {
        if (await api.GetMeAsync(cancellationToken) is null)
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
            return await PageAsync(null, null, "Enter a model for this role.", cancellationToken);
        }

        var result = connectionId is { } connection && !string.IsNullOrWhiteSpace(modelId)
            ? await models.SetRoleAsync(spaceId, role ?? "", connection, modelId.Trim(), cancellationToken)
            : await models.ClearRoleAsync(spaceId, role ?? "", cancellationToken);
        return result.Succeeded ? Redirect("/settings/models") : await PageAsync(null, null, result.Error, cancellationToken);
    }

    private async Task<IActionResult> PageAsync(Guid? testedId, ModelTestResult? tested, string? error, CancellationToken cancellationToken)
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
            error);
        return View("Index", page);
    }
}
