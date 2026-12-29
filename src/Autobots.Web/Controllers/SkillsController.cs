using Autobots.Web.Models;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace Autobots.Web.Controllers;

/// <summary>Lists the skills of the space. A person adds a skill with its files and picks the bots that use it.</summary>
public sealed class SkillsController(IApiClient api, IBotApiClient bots, IKnowledgeApiClient knowledge) : Controller
{
    [HttpGet("/skills")]
    public async Task<IActionResult> Index(CancellationToken cancellationToken) =>
        await BotSpaces.CurrentAsync(api, Request, cancellationToken) is { } space
            ? await PageAsync(space, null, null, cancellationToken)
            : Redirect("/sign-in");

    [HttpPost("/skills")]
    [RequestSizeLimit(4_000_000)]
    public async Task<IActionResult> Create(string? name, string? description, string? instructions, CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        var draft = new SkillInput((name ?? "").Trim(), (description ?? "").Trim(), (instructions ?? "").Trim());
        var error = await knowledge.CreateSkillAsync(space, draft, cancellationToken);
        return error is null ? Redirect("/skills") : await PageAsync(space, draft, error, cancellationToken);
    }

    /// <summary>Adds skills to the space from a zip file, a folder or a GitHub repository. The skills are not attached to a bot yet.</summary>
    [HttpPost("/skills/install")]
    [RequestSizeLimit(8L * 1024 * 1024)]
    [RequestFormLimits(ValueCountLimit = 10_000)]
    public async Task<IActionResult> Install(IFormFile? zip, List<IFormFile>? folder, string? source, CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        var outcome = await SkillUpload.InstallAsync(knowledge, space, null, zip, folder, source, cancellationToken);
        var message = outcome.Error ?? (outcome.Skipped.Count > 0 ? string.Join(" ", outcome.Skipped) : null);
        return message is null ? Redirect("/skills") : await PageAsync(space, null, message, cancellationToken);
    }

    [HttpPost("/skills/{id:guid}/delete")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        var error = await knowledge.DeleteSkillAsync(space, id, cancellationToken);
        return error is null ? Redirect("/skills") : await PageAsync(space, null, error, cancellationToken);
    }

    /// <summary>Saves which bots use the skill. A bot without a mark does not use it.</summary>
    [HttpPost("/skills/{id:guid}/bots")]
    public async Task<IActionResult> SetBots(Guid id, Guid[]? botIds, CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        if ((await knowledge.ListSkillsAsync(space, cancellationToken)).FirstOrDefault(s => s.Id == id) is not { } skill)
        {
            return NotFound();
        }

        var wanted = botIds ?? [];
        foreach (var bot in await bots.ListAsync(space, cancellationToken))
        {
            var want = wanted.Contains(bot.Id);
            if (want != skill.BotIds.Contains(bot.Id) && await knowledge.SetSkillAttachedAsync(space, bot.Id, id, want, cancellationToken) is { } error)
            {
                return await PageAsync(space, null, error, cancellationToken);
            }
        }

        return Redirect("/skills");
    }

    [HttpPost("/skills/{id:guid}/bots/{botId:guid}")]
    public async Task<IActionResult> SetBot(Guid id, Guid botId, bool attached, CancellationToken cancellationToken)
    {
        var asyncRequest = Request.Headers.XRequestedWith == "XMLHttpRequest";
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return asyncRequest ? Unauthorized() : Redirect("/sign-in");
        }

        var error = await knowledge.SetSkillAttachedAsync(space, botId, id, attached, cancellationToken);
        if (error is not null)
        {
            return asyncRequest ? BadRequest(new { error }) : await PageAsync(space, null, error, cancellationToken);
        }

        return asyncRequest ? NoContent() : Redirect("/skills");
    }

    private async Task<IActionResult> PageAsync(Guid space, SkillInput? draft, string? error, CancellationToken cancellationToken)
    {
        ViewData["SignedIn"] = true;
        ViewData["Title"] = "Skills";
        return View("Index", new SkillsPage(
            await knowledge.ListSkillsAsync(space, cancellationToken), await bots.ListAsync(space, cancellationToken), draft, error));
    }
}
