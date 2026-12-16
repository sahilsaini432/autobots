using Autobots.Web.Models;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace Autobots.Web.Controllers;

/// <summary>Lists the skills of the space. A person adds a skill with its files and picks the bots that use it.</summary>
public sealed class SkillsController(IApiClient api, IBotApiClient bots, IKnowledgeApiClient knowledge) : Controller
{
    /// <summary>The most bytes of one uploaded skill file. The API refuses longer text.</summary>
    public const int MaxFileBytes = 100_000;

    [HttpGet("/skills")]
    public async Task<IActionResult> Index(CancellationToken cancellationToken) =>
        await BotSpaces.CurrentAsync(api, Request, cancellationToken) is { } space
            ? await PageAsync(space, null, null, cancellationToken)
            : Redirect("/sign-in");

    [HttpPost("/skills")]
    [RequestSizeLimit(4_000_000)]
    public async Task<IActionResult> Create(string? name, string? description, string? instructions, List<IFormFile>? files, CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        var draft = new SkillInput((name ?? "").Trim(), (description ?? "").Trim(), (instructions ?? "").Trim(), []);
        List<SkillFileInput> read = [];
        foreach (var file in files ?? [])
        {
            if (file.Length > MaxFileBytes)
            {
                return await PageAsync(space, draft, $"The file {file.FileName} is too large. A skill file can have at most 100 KB of text.", cancellationToken);
            }

            using var reader = new StreamReader(file.OpenReadStream());
            read.Add(new SkillFileInput(Path.GetFileName(file.FileName), await reader.ReadToEndAsync(cancellationToken)));
        }

        var error = await knowledge.CreateSkillAsync(space, draft with { Files = read }, cancellationToken);
        return error is null ? Redirect("/skills") : await PageAsync(space, draft, error, cancellationToken);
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

    private async Task<IActionResult> PageAsync(Guid space, SkillInput? draft, string? error, CancellationToken cancellationToken)
    {
        ViewData["SignedIn"] = true;
        ViewData["Title"] = "Skills";
        return View("Index", new SkillsPage(
            await knowledge.ListSkillsAsync(space, cancellationToken), await bots.ListAsync(space, cancellationToken), draft, error));
    }
}
