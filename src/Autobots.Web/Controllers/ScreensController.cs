using Autobots.Web.Models;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace Autobots.Web.Controllers;

public sealed class ScreensController(IApiClient api, IScreenApiClient screens) : Controller
{
    [HttpGet("/bots/{id:guid}/screen")]
    public async Task<IActionResult> Index(Guid id, string? error, string? tab, CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        ViewData["SignedIn"] = true;
        ViewData["Title"] = "Screen";
        var result = await screens.GetAsync(space, id, true, cancellationToken);
        return result.Screen is { } screen
            ? View("Screen", new ScreenPage(id, screen.Url, screen.Interactive, error, tab == "shell"))
            : View("Screen", new ScreenPage(id, null, false, result.Error ?? error ?? "The screen is not available."));
    }

    /// <summary>The screen panel of the chat page. It never starts a stopped computer.</summary>
    [HttpGet("/bots/{id:guid}/screen/panel")]
    public async Task<IActionResult> Panel(Guid id, CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return NotFound();
        }

        var result = await screens.GetAsync(space, id, false, cancellationToken);
        if (!result.Succeeded)
        {
            return NoContent();
        }

        return PartialView("_Panel", new ScreenPage(id, result.Screen?.Url, false, null));
    }

    [HttpPost("/bots/{id:guid}/screen/takeover")]
    public Task<IActionResult> Takeover(Guid id, string? then, CancellationToken cancellationToken) =>
        ChangeAsync(id, screens.TakeoverAsync, then == "shell" ? "shell" : null, cancellationToken);

    [HttpPost("/bots/{id:guid}/screen/release")]
    public Task<IActionResult> Release(Guid id, CancellationToken cancellationToken) =>
        ChangeAsync(id, screens.ReleaseAsync, null, cancellationToken);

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

    /// <summary>Gives control back without a redirect, for the chat page and its beacon when the page closes.</summary>
    [HttpPost("/bots/{id:guid}/screen/give-back")]
    public async Task<IActionResult> GiveBack(Guid id, CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return Unauthorized();
        }

        var result = await screens.ReleaseAsync(space, id, cancellationToken);
        return result.Succeeded
            ? NoContent()
            : StatusCode(StatusCodes.Status409Conflict, new { error = result.Error ?? "The screen is not available." });
    }

    /// <summary>Takes control of the computer, starts a shell and returns its gateway URL for the terminal of the page. For the holder of control, a takeover only renews the lease.</summary>
    [HttpPost("/bots/{id:guid}/screen/terminal")]
    public async Task<IActionResult> Terminal(Guid id, CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return Unauthorized();
        }

        var takeover = await screens.TakeoverAsync(space, id, cancellationToken);
        if (!takeover.Succeeded)
        {
            return StatusCode(StatusCodes.Status409Conflict, new { error = takeover.Error ?? "The screen is not available." });
        }

        var result = await screens.TerminalAsync(space, id, cancellationToken);
        return result.Screen is { } screen
            ? Json(new { url = screen.Url })
            : StatusCode(StatusCodes.Status403Forbidden, new { error = result.Error ?? "Take control first." });
    }

    private async Task<IActionResult> ChangeAsync(Guid id, Func<Guid, Guid, CancellationToken, Task<ScreenResult>> change, string? tab, CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        var result = await change(space, id, cancellationToken);
        var back = result.Succeeded
            ? $"/bots/{id}/screen" + (tab is null ? "" : $"?tab={tab}")
            : $"/bots/{id}/screen?error={Uri.EscapeDataString(result.Error ?? "The screen is not available.")}" + (tab is null ? "" : $"&tab={tab}");
        return Redirect(back);
    }
}
