using Autobots.Web.Models;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace Autobots.Web.Controllers;

public sealed class SettingsController(IApiClient api, ISecurityApi security, IComputerApiClient computers, INotificationApiClient notifications) : Controller
{
    [HttpGet("/settings")]
    public Task<IActionResult> Index(CancellationToken cancellationToken) => PageAsync("Index", null, null, cancellationToken);

    [HttpGet("/settings/computers")]
    public Task<IActionResult> ComputersPage(CancellationToken cancellationToken) => PageAsync("Computers", null, null, cancellationToken);

    [HttpGet("/settings/notifications")]
    public Task<IActionResult> NotificationsPage(CancellationToken cancellationToken) => PageAsync("Notifications", null, null, cancellationToken);

    [HttpPost("/settings/api-keys")]
    public async Task<IActionResult> CreateApiKey(string? name, CancellationToken cancellationToken)
    {
        if (await api.GetMeAsync(cancellationToken) is null)
        {
            return Redirect("/sign-in");
        }

        var created = await security.CreateApiKeyAsync(name ?? "", cancellationToken);
        return await PageAsync("Index", created, created is null ? "Enter a name of up to 100 characters." : null, cancellationToken);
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
        return result.Succeeded ? Redirect("/settings/computers") : await PageAsync("Computers", null, result.Error, cancellationToken);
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
        return error is null ? Redirect("/settings/notifications") : await PageAsync("Notifications", null, error, cancellationToken);
    }

    private async Task<IActionResult> PageAsync(string view, NewApiKey? created, string? error, CancellationToken cancellationToken)
    {
        var me = await api.GetMeAsync(cancellationToken);
        if (me is null)
        {
            return Redirect("/sign-in");
        }

        ViewData["SignedIn"] = true;
        // The secret is on this response only. Tell caches not to keep it.
        Response.Headers.CacheControl = "no-store";
        var space = BotSpaces.Pick(await api.GetSpacesAsync(cancellationToken), Request);
        var page = view switch
        {
            "Computers" => new SettingsPage([], [], Error: error, Computers: space is { } id ? await computers.GetSettingsAsync(id, cancellationToken) : null),
            "Notifications" => new SettingsPage([], [], Error: error, Notifications: space is { } current ? await notifications.GetSettingsAsync(current, cancellationToken) : null),
            _ => new SettingsPage(await security.ListApiKeysAsync(cancellationToken), await security.ListPasskeysAsync(cancellationToken), created, error, IsAdmin: me.IsAdmin),
        };
        return View(view, page);
    }
}
