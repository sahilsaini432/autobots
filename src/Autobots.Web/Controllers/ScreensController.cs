using Autobots.Web.Models;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace Autobots.Web.Controllers;

public sealed class ScreensController(IApiClient api, IScreenApiClient screens) : Controller
{
    [HttpGet("/bots/{id:guid}/screen")]
    public async Task<IActionResult> Index(Guid id, string? error, CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        ViewData["SignedIn"] = true;
        ViewData["Title"] = "Screen";
        var result = await screens.GetAsync(space, id, cancellationToken);
        return result.Screen is { } screen
            ? View("Screen", new ScreenPage(id, screen.Url, screen.Interactive, error))
            : View("Screen", new ScreenPage(id, null, false, result.Error ?? error ?? "The screen is not available."));
    }

    [HttpPost("/bots/{id:guid}/screen/takeover")]
    public Task<IActionResult> Takeover(Guid id, CancellationToken cancellationToken) =>
        ChangeAsync(id, screens.TakeoverAsync, cancellationToken);

    [HttpPost("/bots/{id:guid}/screen/release")]
    public Task<IActionResult> Release(Guid id, CancellationToken cancellationToken) =>
        ChangeAsync(id, screens.ReleaseAsync, cancellationToken);

    /// <summary>The heartbeat of an open control page; the API ends the lease without it.</summary>
    [HttpPost("/bots/{id:guid}/screen/renew")]
    public async Task<IActionResult> Renew(Guid id, CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return NotFound();
        }

        await screens.RenewAsync(space, id, cancellationToken);
        return NoContent();
    }

    private async Task<IActionResult> ChangeAsync(Guid id, Func<Guid, Guid, CancellationToken, Task<ScreenResult>> change, CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        var result = await change(space, id, cancellationToken);
        var back = result.Succeeded
            ? $"/bots/{id}/screen"
            : $"/bots/{id}/screen?error={Uri.EscapeDataString(result.Error ?? "The screen is not available.")}";
        return Redirect(back);
    }
}
