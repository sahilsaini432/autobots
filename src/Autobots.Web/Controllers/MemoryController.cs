using Autobots.Web.Models;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace Autobots.Web.Controllers;

/// <summary>Shows what the bots of the space remember, and lets a person add and delete facts.</summary>
public sealed class MemoryController(IApiClient api, IBotApiClient bots, IKnowledgeApiClient knowledge) : Controller
{
    [HttpGet("/settings/memory")]
    public async Task<IActionResult> Index(CancellationToken cancellationToken) =>
        await BotSpaces.CurrentAsync(api, Request, cancellationToken) is { } space
            ? await PageAsync(space, null, cancellationToken)
            : Redirect("/sign-in");

    [HttpPost("/settings/memory")]
    public async Task<IActionResult> Add(string? content, Guid? botId, CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        var error = await knowledge.AddFactAsync(space, botId, (content ?? "").Trim(), cancellationToken);
        return error is null ? Redirect("/settings/memory") : await PageAsync(space, error, cancellationToken);
    }

    [HttpPost("/settings/memory/{id:guid}/delete")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        var error = await knowledge.DeleteFactAsync(space, id, cancellationToken);
        return error is null ? Redirect("/settings/memory") : await PageAsync(space, error, cancellationToken);
    }

    private async Task<IActionResult> PageAsync(Guid space, string? error, CancellationToken cancellationToken)
    {
        var botList = await bots.ListAsync(space, cancellationToken);
        var facts = await knowledge.ListFactsAsync(space, cancellationToken);
        // Shared facts first, then the bots in the order of the bot list. Facts of an archived bot are not shown.
        List<MemoryGroup> groups = [new("Shared with all bots", [.. facts.Where(f => f.BotId is null)])];
        groups.AddRange(botList.Select(b => new MemoryGroup(b.Name, [.. facts.Where(f => f.BotId == b.Id)])).Where(g => g.Facts.Count > 0));
        ViewData["SignedIn"] = true;
        ViewData["Title"] = "Memory";
        return View("Index", new MemoryPage(groups, botList, error));
    }
}
