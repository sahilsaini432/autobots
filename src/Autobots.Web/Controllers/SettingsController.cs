using Autobots.Web.Models;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace Autobots.Web.Controllers;

public sealed class SettingsController(IApiClient api, ISecurityApi security) : Controller
{
    [HttpGet("/settings")]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        if (await api.GetMeAsync(cancellationToken) is null)
        {
            return Redirect("/sign-in");
        }

        return await PageAsync(null, null, cancellationToken);
    }

    [HttpPost("/settings/api-keys")]
    public async Task<IActionResult> CreateApiKey(string? name, CancellationToken cancellationToken)
    {
        if (await api.GetMeAsync(cancellationToken) is null)
        {
            return Redirect("/sign-in");
        }

        var created = await security.CreateApiKeyAsync(name ?? "", cancellationToken);
        return await PageAsync(created, created is null ? "Enter a name of up to 100 characters." : null, cancellationToken);
    }

    [HttpPost("/settings/api-keys/{id:guid}/revoke")]
    public async Task<IActionResult> RevokeApiKey(Guid id, CancellationToken cancellationToken)
    {
        await security.RevokeApiKeyAsync(id, cancellationToken);
        return Redirect("/settings");
    }

    [HttpPost("/settings/passkeys/remove")]
    public async Task<IActionResult> RemovePasskey(string id, CancellationToken cancellationToken)
    {
        await security.RemovePasskeyAsync(id, cancellationToken);
        return Redirect("/settings");
    }

    private async Task<IActionResult> PageAsync(NewApiKey? created, string? error, CancellationToken cancellationToken)
    {
        ViewData["SignedIn"] = true;
        // The secret is on this response only. Tell caches not to keep it.
        Response.Headers.CacheControl = "no-store";
        var keys = await security.ListApiKeysAsync(cancellationToken);
        var passkeys = await security.ListPasskeysAsync(cancellationToken);
        return View("Index", new SettingsPage(keys, passkeys, created, error));
    }
}
