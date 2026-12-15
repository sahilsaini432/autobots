using Autobots.Web.Models;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace Autobots.Web.Controllers;

public sealed class RoutinesController(IApiClient api, IBotApiClient bots, IRoutineApiClient routines) : Controller
{
    [HttpGet("/routines")]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        return await PageAsync(space, null, null, cancellationToken);
    }

    [HttpPost("/routines")]
    public async Task<IActionResult> Create(Guid botId, string? name, string? prompt, string? cron, CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        var input = new RoutineInput(botId, (name ?? "").Trim(), (prompt ?? "").Trim(), (cron ?? "").Trim());
        var result = await routines.CreateAsync(space, input, cancellationToken);
        return result.Succeeded ? Redirect("/routines") : await PageAsync(space, input, result.Error, cancellationToken);
    }

    [HttpPost("/routines/{id:guid}/pause")]
    public Task<IActionResult> Pause(Guid id, CancellationToken cancellationToken) =>
        ChangeAsync((space, ct) => routines.PauseAsync(space, id, ct), cancellationToken);

    [HttpPost("/routines/{id:guid}/resume")]
    public Task<IActionResult> Resume(Guid id, CancellationToken cancellationToken) =>
        ChangeAsync((space, ct) => routines.ResumeAsync(space, id, ct), cancellationToken);

    [HttpPost("/routines/{id:guid}/delete")]
    public Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken) =>
        ChangeAsync((space, ct) => routines.DeleteAsync(space, id, ct), cancellationToken);

    private async Task<IActionResult> ChangeAsync(Func<Guid, CancellationToken, Task<RoutineResult>> change, CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        var result = await change(space, cancellationToken);
        return result.Missing ? NotFound() : Redirect("/routines");
    }

    private async Task<IActionResult> PageAsync(Guid space, RoutineInput? draft, string? error, CancellationToken cancellationToken)
    {
        var botList = await bots.ListAsync(space, cancellationToken);
        var rows = (await routines.ListAsync(space, cancellationToken))
            .Select(r => new RoutineRow(r, botList.FirstOrDefault(b => b.Id == r.BotId)?.Name ?? "Archived bot"))
            .ToList();
        ViewData["SignedIn"] = true;
        ViewData["Title"] = "Routines";
        return View("Index", new RoutineListPage(rows, botList, draft, error));
    }
}
