using Autobots.Web.Models;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace Autobots.Web.Controllers;

public sealed class SettingsController(IApiClient api, ISecurityApi security, IComputerApiClient computers, INotificationApiClient notifications) : Controller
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

    /// <summary>Picks the provider of new computers in the current space.</summary>
    [HttpPost("/settings/computers")]
    public async Task<IActionResult> SetComputerProvider(string? provider, CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        var result = await computers.SetProviderAsync(space, provider ?? "", cancellationToken);
        return result.Succeeded ? Redirect("/settings") : await PageAsync(null, result.Error, cancellationToken);
    }

    /// <summary>Saves what the account wants a push for in the current space.</summary>
    [HttpPost("/settings/notifications")]
    public async Task<IActionResult> SetNotifications(bool replies, bool approvals, bool routines, CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        var error = await notifications.SetSettingsAsync(space, new NotificationSettingsInfo(replies, approvals, routines), cancellationToken);
        return error is null ? Redirect("/settings") : await PageAsync(null, error, cancellationToken);
    }

    private async Task<IActionResult> PageAsync(NewApiKey? created, string? error, CancellationToken cancellationToken)
    {
        ViewData["SignedIn"] = true;
        // The secret is on this response only. Tell caches not to keep it.
        Response.Headers.CacheControl = "no-store";
        var keys = await security.ListApiKeysAsync(cancellationToken);
        var passkeys = await security.ListPasskeysAsync(cancellationToken);
        var space = await BotSpaces.CurrentAsync(api, Request, cancellationToken);
        var computerSettings = space is { } id ? await computers.GetSettingsAsync(id, cancellationToken) : null;
        var notificationSettings = space is { } current ? await notifications.GetSettingsAsync(current, cancellationToken) : null;
        var me = await api.GetMeAsync(cancellationToken);
        return View("Index", new SettingsPage(keys, passkeys, created, error, computerSettings, notificationSettings, me?.IsAdmin == true));
    }
}
