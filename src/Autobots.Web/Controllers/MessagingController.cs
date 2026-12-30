using Autobots.Web.Models;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace Autobots.Web.Controllers;

/// <summary>The page where a member connects a bot to a messaging app, for example a Discord bot token.</summary>
public sealed class MessagingController(IApiClient api, IBotApiClient bots, IMessagingApiClient messaging) : Controller
{
    [HttpGet("/bots/{id:guid}/messaging")]
    public async Task<IActionResult> Index(Guid id, CancellationToken cancellationToken) =>
        await CurrentSpaceAsync(cancellationToken) is { } space ? await PageAsync(space, id, null, cancellationToken: cancellationToken) : Redirect("/sign-in");

    [HttpPost("/bots/{id:guid}/messaging/{provider}")]
    public async Task<IActionResult> Connect(Guid id, string provider, Dictionary<string, string?>? fields, CancellationToken cancellationToken)
    {
        if (await CurrentSpaceAsync(cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        var trimmed = (fields ?? []).ToDictionary(pair => pair.Key, pair => (pair.Value ?? "").Trim());
        var result = await messaging.ConnectAsync(space, id, provider, trimmed, cancellationToken);
        return result.Succeeded ? Redirect($"/bots/{id}/messaging") : await PageAsync(space, id, result.Error, provider, trimmed, cancellationToken);
    }

    [HttpPost("/bots/{id:guid}/messaging/{provider}/disconnect")]
    public async Task<IActionResult> Disconnect(Guid id, string provider, CancellationToken cancellationToken)
    {
        if (await CurrentSpaceAsync(cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        var result = await messaging.DisconnectAsync(space, id, provider, cancellationToken);
        return result.Succeeded ? Redirect($"/bots/{id}/messaging") : await PageAsync(space, id, result.Error, cancellationToken: cancellationToken);
    }

    private Task<Guid?> CurrentSpaceAsync(CancellationToken cancellationToken) => BotSpaces.CurrentAsync(api, Request, cancellationToken);

    [HttpPost("/bots/{id:guid}/messaging/{provider}/notifications")]
    public async Task<IActionResult> Notifications(Guid id, string provider, Guid? threadId, CancellationToken cancellationToken)
    {
        if (await CurrentSpaceAsync(cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        var result = await messaging.SetNotificationsAsync(space, id, provider, threadId, cancellationToken);
        return result.Succeeded ? Redirect($"/bots/{id}/messaging") : await PageAsync(space, id, result.Error, cancellationToken: cancellationToken);
    }

    private async Task<IActionResult> PageAsync(Guid spaceId, Guid botId, string? error, string? failedProvider = null, Dictionary<string, string>? submittedFields = null, CancellationToken cancellationToken = default)
    {
        var bot = (await bots.GetAsync(spaceId, botId, cancellationToken)).Bot;
        if (bot is null)
        {
            return NotFound();
        }

        var apps = await messaging.AppsAsync(cancellationToken);
        var preserved = new Dictionary<string, string>();
        if (failedProvider is not null && submittedFields is not null)
        {
            var app = apps.FirstOrDefault(a => a.Id == failedProvider);
            if (app is not null)
            {
                foreach (var field in app.Fields ?? [])
                {
                    if (!field.Secret && submittedFields.TryGetValue(field.Name, out var value))
                    {
                        preserved[field.Name] = value;
                    }
                }
            }
        }

        ViewData["SignedIn"] = true;
        ViewData["Title"] = "Messaging apps";
        // The page never shows a token, but keep the page out of shared caches anyway.
        Response.Headers.CacheControl = "no-store";
        var connections = await messaging.ConnectionsAsync(spaceId, botId, cancellationToken);
        var notifications = new Dictionary<string, MessagingNotificationsInfo>();
        foreach (var connection in connections)
        {
            notifications[connection.Provider] = await messaging.NotificationsAsync(spaceId, botId, connection.Provider, cancellationToken);
        }

        return View("Index", new MessagingPage(
            botId,
            bot.Name,
            apps,
            connections,
            error,
            failedProvider,
            preserved,
            notifications));
    }
}
