using Autobots.Web.Models;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace Autobots.Web.Controllers;

public sealed class BotsController(IApiClient api, IBotApiClient bots, IComputerApiClient computers, IModelApiClient models, IKnowledgeApiClient knowledge, IIntegrationApiClient integrations) : Controller
{
    [HttpGet("/bots/new")]
    public async Task<IActionResult> New(string? template, CancellationToken cancellationToken)
    {
        if (await CurrentSpaceAsync(cancellationToken) is not { } space)
        {
            return SignIn();
        }

        var form = BotTemplates.Find(template) is { } found
            ? new BotForm(null, found.Name, found.Description, found.Instructions, found.Color, UsesComputer: found.UsesComputer, TemplateId: found.Id)
            : BotForm.Empty();
        return await NewForm(form, space, cancellationToken);
    }

    [HttpPost("/bots")]
    public async Task<IActionResult> Create(
        string? name, string? description, string? instructions, string? color, bool? usesComputer, string? computerImage,
        Guid? modelConnectionId, string? modelId, CancellationToken cancellationToken)
    {
        if (await CurrentSpaceAsync(cancellationToken) is not { } space)
        {
            return SignIn();
        }

        var input = ToInput(name, description, instructions, color, usesComputer, modelConnectionId, modelId) with { ComputerImage = computerImage };
        var result = await bots.CreateAsync(space, input, cancellationToken);
        return result.Succeeded
            ? Redirect("/")
            : await NewForm(new BotForm(null, input.Name, input.Description, input.Instructions, input.Color, result.Error,
                UsesComputer: input.UsesComputer == true, ModelConnectionId: input.ModelConnectionId, ModelId: input.ModelId,
                ComputerImage: input.ComputerImage), space, cancellationToken);
    }

    [HttpGet("/bots/{id:guid}")]
    public async Task<IActionResult> Settings(Guid id, CancellationToken cancellationToken)
    {
        if (await CurrentSpaceInfoAsync(cancellationToken) is not { } spaceInfo)
        {
            return SignIn();
        }

        var space = spaceInfo.Id;
        var result = await bots.GetAsync(space, id, cancellationToken);
        return result.Bot is { } bot
            ? await Form(BotForm.From(bot) with
            {
                Tools = await bots.ListToolsAsync(space, id, cancellationToken),
                ComputersOffered = await ComputersOfferedAsync(space, cancellationToken),
                Secrets = bot.UsesComputer ? await bots.ListSecretsAsync(space, id, cancellationToken) : null,
                Skills = await knowledge.ListSkillsAsync(space, cancellationToken),
                Integrations = await IntegrationsForAsync(spaceInfo, cancellationToken),
            }, cancellationToken)
            : NotFound();
    }

    [HttpPost("/bots/{id:guid}")]
    public async Task<IActionResult> Save(
        Guid id, string? name, string? description, string? instructions, string? color, bool? usesComputer,
        Guid? modelConnectionId, string? modelId, string[]? askFirst, bool toolsShown, Guid[]? skillIds, bool skillsShown,
        Guid[]? integrationIds, bool integrationsShown, string? section, CancellationToken cancellationToken)
    {
        if (await CurrentSpaceInfoAsync(cancellationToken) is not { } spaceInfo)
        {
            return SignIn();
        }

        var space = spaceInfo.Id;

        if (section is not (null or "details" or "tools" or "skills" or "integrations"))
        {
            return BadRequest();
        }

        if (section is null or "details")
        {
            var input = ToInput(name, description, instructions, color, usesComputer, modelConnectionId, modelId);
            var result = await bots.UpdateAsync(space, id, input, cancellationToken);
            if (result.Missing)
            {
                return NotFound();
            }

            if (!result.Succeeded)
            {
                return await Form(new BotForm(id, input.Name, input.Description, input.Instructions, input.Color, result.Error,
                    await bots.ListToolsAsync(space, id, cancellationToken), await ComputersOfferedAsync(space, cancellationToken), input.UsesComputer == true,
                    ModelConnectionId: input.ModelConnectionId, ModelId: input.ModelId), cancellationToken);
            }
        }
        else if ((await bots.GetAsync(space, id, cancellationToken)).Bot is null)
        {
            return NotFound();
        }

        // The form lists each tool with a switch "Ask me first". A tool with the switch off runs without a question.
        if (toolsShown && section is (null or "tools"))
        {
            foreach (var tool in (await bots.ListToolsAsync(space, id, cancellationToken)).Where(t => t.Available))
            {
                var wanted = askFirst?.Contains(tool.Name) == true;
                if (wanted != tool.AskFirst)
                {
                    await bots.SetAskFirstAsync(space, id, tool.Name, wanted, cancellationToken);
                }
            }
        }

        // The Skills block lists each skill of the space with a switch. The switch marks the bots that use the skill.
        if (skillsShown && section is (null or "skills"))
        {
            foreach (var skill in await knowledge.ListSkillsAsync(space, cancellationToken))
            {
                var wanted = skillIds?.Contains(skill.Id) == true;
                if (wanted != skill.BotIds.Contains(id))
                {
                    await knowledge.SetSkillAttachedAsync(space, id, skill.Id, wanted, cancellationToken);
                }
            }
        }

        // The MCP servers block lists each integration of the space with a switch. The switch marks the bots that use the integration.
        if (integrationsShown && section is (null or "integrations") && spaceInfo.Role is ("owner" or "admin"))
        {
            foreach (var integration in await integrations.ListAsync(space, cancellationToken))
            {
                var wanted = integrationIds?.Contains(integration.Id) == true;
                if (wanted != integration.BotIds.Contains(id))
                {
                    var changed = await integrations.SetAttachedAsync(space, id, integration.Id, wanted, cancellationToken);
                    if (!changed.Succeeded)
                    {
                        return await ErrorFormAsync(spaceInfo, id, changed.Error ?? "Something went wrong. Try again.", cancellationToken);
                    }
                }
            }
        }

        return Redirect("/");
    }

    /// <summary>Deletes the bot with its chats, files, pages, memory, routines and its own computer.</summary>
    [HttpPost("/bots/{id:guid}/delete")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        if (await CurrentSpaceAsync(cancellationToken) is not { } space)
        {
            return SignIn();
        }

        var result = await bots.DeleteAsync(space, id, cancellationToken);
        return result.Missing ? NotFound() : Redirect("/");
    }

    /// <summary>Deletes the computer of the bot. The files in its home folder stay; the next tool call makes a new computer.</summary>
    [HttpPost("/bots/{id:guid}/computer/delete")]
    public async Task<IActionResult> DeleteComputer(Guid id, CancellationToken cancellationToken)
    {
        if (await CurrentSpaceAsync(cancellationToken) is not { } space)
        {
            return SignIn();
        }

        var result = await computers.DeleteAsync(space, id, cancellationToken);
        if (result.Succeeded)
        {
            return Redirect($"/bots/{id}");
        }

        var bot = (await bots.GetAsync(space, id, cancellationToken)).Bot;
        return bot is null ? NotFound() : await Form(BotForm.From(bot) with { Error = result.Error, ComputersOffered = true }, cancellationToken);
    }

    /// <summary>The power control of the chat page. A bot without a computer gets no content, so the control stays hidden.</summary>
    [HttpGet("/bots/{id:guid}/computer/power")]
    public async Task<IActionResult> Power(Guid id, CancellationToken cancellationToken)
    {
        if (await CurrentSpaceAsync(cancellationToken) is not { } space)
        {
            return NotFound();
        }

        return await computers.IsRunningAsync(space, id, cancellationToken) is { } running
            ? PartialView("_ComputerPower", new ComputerPower(id, running, null))
            : NoContent();
    }

    [HttpPost("/bots/{id:guid}/computer/start")]
    public Task<IActionResult> StartComputer(Guid id, string? returnUrl, CancellationToken cancellationToken) =>
        PowerAsync(id, true, returnUrl, cancellationToken);

    /// <summary>Stops the computer of the bot. The page closes its terminal and screen, which need a computer that runs.</summary>
    [HttpPost("/bots/{id:guid}/computer/stop")]
    public Task<IActionResult> StopComputer(Guid id, string? returnUrl, CancellationToken cancellationToken) =>
        PowerAsync(id, false, returnUrl, cancellationToken);

    /// <summary>The bot menu sends <paramref name="returnUrl"/> and gets that page again. The power card sends none and gets the card.</summary>
    private async Task<IActionResult> PowerAsync(Guid id, bool start, string? returnUrl, CancellationToken cancellationToken)
    {
        if (await CurrentSpaceInfoAsync(cancellationToken) is not { } spaceInfo)
        {
            return NotFound();
        }

        var space = spaceInfo.Id;
        var result = start ? await computers.StartAsync(space, id, cancellationToken) : await computers.StopAsync(space, id, cancellationToken);
        if (returnUrl is not null)
        {
            return result.Succeeded
                ? LocalRedirect(Url.IsLocalUrl(returnUrl) ? returnUrl : "/")
                : await ErrorFormAsync(spaceInfo, id, result.Error, cancellationToken);
        }

        if (result.Succeeded && !start)
        {
            Response.Headers["HX-Trigger"] = "computer:stopped";
        }

        return PartialView("_ComputerPower", new ComputerPower(id, result.Succeeded ? start : !start, result.Error));
    }

    /// <summary>Adds or replaces a secret of the bot. The value never goes into a redirect URL.</summary>
    [HttpPost("/bots/{id:guid}/secrets")]
    public async Task<IActionResult> AddSecret(Guid id, string? name, string? value, CancellationToken cancellationToken)
    {
        if (await CurrentSpaceInfoAsync(cancellationToken) is not { } spaceInfo)
        {
            return SignIn();
        }

        var space = spaceInfo.Id;
        var error = await bots.SetSecretAsync(space, id, (name ?? "").Trim(), value ?? "", cancellationToken);
        return error is null ? Redirect($"/bots/{id}") : await ErrorFormAsync(spaceInfo, id, error, cancellationToken);
    }

    /// <summary>Adds a skill to the bot from a zip file, a folder or a GitHub repository. The bot gets the new skills.</summary>
    [HttpPost("/bots/{id:guid}/skills")]
    [RequestSizeLimit(8L * 1024 * 1024)]
    [RequestFormLimits(ValueCountLimit = 10_000)]
    public async Task<IActionResult> AddSkill(Guid id, IFormFile? zip, List<IFormFile>? folder, string? source, CancellationToken cancellationToken)
    {
        if (await CurrentSpaceInfoAsync(cancellationToken) is not { } spaceInfo)
        {
            return SignIn();
        }

        var space = spaceInfo.Id;
        var outcome = await SkillUpload.InstallAsync(knowledge, space, id, zip, folder, source, cancellationToken);
        var message = outcome.Error ?? (outcome.Skipped.Count > 0 ? string.Join(" ", outcome.Skipped) : null);
        return message is null ? Redirect($"/bots/{id}") : await ErrorFormAsync(spaceInfo, id, message, cancellationToken);
    }

    /// <summary>Shows the settings of the bot with the error of an action that failed.</summary>
    private async Task<IActionResult> ErrorFormAsync(SpaceInfo spaceInfo, Guid id, string? error, CancellationToken cancellationToken)
    {
        var space = spaceInfo.Id;
        var result = await bots.GetAsync(space, id, cancellationToken);
        return result.Bot is { } bot
            ? await Form(BotForm.From(bot) with
            {
                Error = error,
                Tools = await bots.ListToolsAsync(space, id, cancellationToken),
                ComputersOffered = await ComputersOfferedAsync(space, cancellationToken),
                Secrets = await bots.ListSecretsAsync(space, id, cancellationToken),
                Skills = await knowledge.ListSkillsAsync(space, cancellationToken),
                Integrations = await IntegrationsForAsync(spaceInfo, cancellationToken),
            }, cancellationToken)
            : NotFound();
    }

    [HttpPost("/bots/{id:guid}/secrets/{name}/delete")]
    public async Task<IActionResult> DeleteSecret(Guid id, string name, CancellationToken cancellationToken)
    {
        if (await CurrentSpaceAsync(cancellationToken) is not { } space)
        {
            return SignIn();
        }

        await bots.DeleteSecretAsync(space, id, name, cancellationToken);
        return Redirect($"/bots/{id}");
    }

    /// <summary>Returns the space that the browser chose, or the first space of the account.</summary>
    internal async Task<Guid?> CurrentSpaceAsync(CancellationToken cancellationToken) =>
        await BotSpaces.CurrentAsync(api, Request, cancellationToken);

    internal async Task<SpaceInfo?> CurrentSpaceInfoAsync(CancellationToken cancellationToken) =>
        await BotSpaces.CurrentSpaceAsync(api, Request, cancellationToken);

    /// <summary>Returns the integrations for the settings block. A member gets none, and the integration API is not called for a member.</summary>
    private async Task<IReadOnlyList<IntegrationInfo>?> IntegrationsForAsync(SpaceInfo spaceInfo, CancellationToken cancellationToken)
    {
        if (spaceInfo.Role is not ("owner" or "admin"))
        {
            return null;
        }

        return await integrations.ListAsync(spaceInfo.Id, cancellationToken);
    }

    /// <summary>Shows the form of a new bot with the computer images that the space offers.</summary>
    private async Task<IActionResult> NewForm(BotForm form, Guid space, CancellationToken cancellationToken)
    {
        var settings = await computers.GetSettingsAsync(space, cancellationToken);
        return await Form(form with { ComputersOffered = settings?.Provider is not null, ComputerImages = settings?.Images }, cancellationToken);
    }

    /// <summary>Shows the form with the model choices of the person, so every path that shows it carries them.</summary>
    private async Task<IActionResult> Form(BotForm form, CancellationToken cancellationToken)
    {
        ViewData["SignedIn"] = true;
        ViewData["Title"] = form.BotId is null ? "New bot" : "Bot settings";
        return View("Form", form with { Connections = await models.ConnectionsAsync(cancellationToken) });
    }

    private async Task<bool> ComputersOfferedAsync(Guid space, CancellationToken cancellationToken) =>
        (await computers.GetSettingsAsync(space, cancellationToken))?.Provider is not null;

    private RedirectResult SignIn() => Redirect("/sign-in");

    /// <summary>The main model choice sends no connection and no model, even when the browser posts an old model id.</summary>
    private static BotInput ToInput(string? name, string? description, string? instructions, string? color, bool? usesComputer, Guid? modelConnectionId, string? modelId) =>
        new((name ?? "").Trim(), (description ?? "").Trim(), (instructions ?? "").Trim(), BotColors.IsValid(color) ? color! : BotColors.All[0], usesComputer,
            modelConnectionId, modelConnectionId is null ? null : modelId);
}

internal static class BotSpaces
{
    public static async Task<Guid?> CurrentAsync(IApiClient api, HttpRequest request, CancellationToken cancellationToken) =>
        (await CurrentSpaceAsync(api, request, cancellationToken))?.Id;

    public static async Task<SpaceInfo?> CurrentSpaceAsync(IApiClient api, HttpRequest request, CancellationToken cancellationToken)
    {
        if (await api.GetMeAsync(cancellationToken) is null)
        {
            return null;
        }

        return PickSpace(await api.GetSpacesAsync(cancellationToken), request);
    }

    /// <summary>Returns the space of the cookie, or the first space when the cookie names none.</summary>
    public static Guid? Pick(IReadOnlyList<SpaceInfo> spaces, HttpRequest request) => PickSpace(spaces, request)?.Id;

    public static SpaceInfo? PickSpace(IReadOnlyList<SpaceInfo> spaces, HttpRequest request)
    {
        var saved = Guid.TryParse(request.Cookies[HomeController.SpaceCookie], out var id) ? id : (Guid?)null;
        return spaces.FirstOrDefault(s => s.Id == saved) ?? (spaces.Count > 0 ? spaces[0] : null);
    }
}
