using Autobots.Web.Models;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace Autobots.Web.Controllers;

/// <summary>The page where a member connects a bot to a messaging app, for example a Discord bot token.</summary>
public sealed class MessagingController(IApiClient api, IBotApiClient bots, IMessagingApiClient messaging) : Controller
{
    [HttpGet("/bots/{id:guid}/messaging")]
    public async Task<IActionResult> Index(Guid id, CancellationToken cancellationToken) =>
        await CurrentSpaceAsync(cancellationToken) is { } space ? await PageAsync(space, id, null, cancellationToken) : Redirect("/sign-in");

    [HttpPost("/bots/{id:guid}/messaging/{provider}")]
    public async Task<IActionResult> Connect(Guid id, string provider, string? credential, CancellationToken cancellationToken)
    {
        if (await CurrentSpaceAsync(cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        var result = await messaging.ConnectAsync(space, id, provider, (credential ?? "").Trim(), cancellationToken);
        return result.Succeeded ? Redirect($"/bots/{id}/messaging") : await PageAsync(space, id, result.Error, cancellationToken);
    }

    [HttpPost("/bots/{id:guid}/messaging/{provider}/disconnect")]
    public async Task<IActionResult> Disconnect(Guid id, string provider, CancellationToken cancellationToken)
    {
        if (await CurrentSpaceAsync(cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        var result = await messaging.DisconnectAsync(space, id, provider, cancellationToken);
        return result.Succeeded ? Redirect($"/bots/{id}/messaging") : await PageAsync(space, id, result.Error, cancellationToken);
    }

    private Task<Guid?> CurrentSpaceAsync(CancellationToken cancellationToken) => BotSpaces.CurrentAsync(api, Request, cancellationToken);

    private async Task<IActionResult> PageAsync(Guid spaceId, Guid botId, string? error, CancellationToken cancellationToken)
    {
        var bot = (await bots.GetAsync(spaceId, botId, cancellationToken)).Bot;
        if (bot is null)
        {
            return NotFound();
        }

        ViewData["SignedIn"] = true;
        ViewData["Title"] = "Messaging apps";
        // The page never shows a token, but keep the page out of shared caches anyway.
        Response.Headers.CacheControl = "no-store";
        return View("Index", new MessagingPage(
            botId,
            bot.Name,
            await messaging.AppsAsync(cancellationToken),
            await messaging.ConnectionsAsync(spaceId, botId, cancellationToken),
            error));
    }
}
