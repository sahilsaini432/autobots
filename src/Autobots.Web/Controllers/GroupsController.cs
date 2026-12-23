using Autobots.Web.Models;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace Autobots.Web.Controllers;

public sealed class GroupsController(IApiClient api, IBotApiClient bots, IGroupApiClient groups, IChatApiClient chats) : Controller
{
    [HttpGet("/groups/new")]
    public async Task<IActionResult> New(CancellationToken cancellationToken)
    {
        if (await CurrentSpaceInfoAsync(cancellationToken) is not { } spaceInfo)
        {
            return SignIn();
        }

        return await Form(new GroupForm(null, "", null, [], await bots.ListAsync(spaceInfo.Id, cancellationToken)), cancellationToken);
    }

    [HttpPost("/groups")]
    public async Task<IActionResult> Create(string? name, Guid? leadBotId, Guid[]? botIds, CancellationToken cancellationToken)
    {
        if (await CurrentSpaceInfoAsync(cancellationToken) is not { } spaceInfo)
        {
            return SignIn();
        }

        var space = spaceInfo.Id;
        var posted = botIds?.Distinct().ToList() ?? [];
        var input = ToInput(name, leadBotId, posted.ToList());
        var result = await groups.CreateAsync(space, input, cancellationToken);
        if (!result.Succeeded || result.Group is not { } group)
        {
            return await Form(new GroupForm(null, input.Name, input.LeadBotId, posted, await bots.ListAsync(space, cancellationToken), result.Error), cancellationToken);
        }

        var thread = await chats.CreateThreadAsync(space, botId: null, group.Id, cancellationToken);
        return thread.Thread is { } created ? Redirect($"/chats/{created.Id}") : Redirect($"/groups/{group.Id}");
    }

    [HttpGet("/groups/{id:guid}")]
    public async Task<IActionResult> Settings(Guid id, CancellationToken cancellationToken)
    {
        if (await CurrentSpaceInfoAsync(cancellationToken) is not { } spaceInfo)
        {
            return SignIn();
        }

        var result = await groups.GetAsync(spaceInfo.Id, id, cancellationToken);
        return result.Group is { } group
            ? await Form(GroupForm.From(group, await bots.ListAsync(spaceInfo.Id, cancellationToken), spaceInfo.Role is "owner" or "admin"), cancellationToken)
            : NotFound();
    }

    [HttpPost("/groups/{id:guid}")]
    public async Task<IActionResult> Save(Guid id, string? name, Guid? leadBotId, Guid[]? botIds, CancellationToken cancellationToken)
    {
        if (await CurrentSpaceInfoAsync(cancellationToken) is not { } spaceInfo)
        {
            return SignIn();
        }

        var space = spaceInfo.Id;
        var posted = botIds?.Distinct().ToList() ?? [];
        var input = ToInput(name, leadBotId, posted.ToList());
        var result = await groups.UpdateAsync(space, id, input, cancellationToken);
        if (result.Missing)
        {
            return NotFound();
        }

        if (!result.Succeeded)
        {
            return await Form(new GroupForm(id, input.Name, input.LeadBotId, posted, await bots.ListAsync(space, cancellationToken), result.Error, spaceInfo.Role is "owner" or "admin"), cancellationToken);
        }

        return Redirect($"/groups/{id}");
    }

    /// <summary>Deletes the group with its chats. Only an owner or an admin of the space may do it.</summary>
    [HttpPost("/groups/{id:guid}/delete")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        if (await CurrentSpaceInfoAsync(cancellationToken) is not { } spaceInfo)
        {
            return SignIn();
        }

        if (spaceInfo.Role is not ("owner" or "admin"))
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "Only an owner or an admin can delete a group." });
        }

        var result = await groups.DeleteAsync(spaceInfo.Id, id, cancellationToken);
        return result.Missing ? NotFound() : Redirect("/");
    }

    private async Task<IActionResult> Form(GroupForm form, CancellationToken cancellationToken)
    {
        ViewData["SignedIn"] = true;
        ViewData["Title"] = form.GroupId is null ? "New group" : "Group settings";
        return View("Form", form);
    }

    private RedirectResult SignIn() => Redirect("/sign-in");

    /// <summary>The lead is part of the group even when its switch is off.</summary>
    private static GroupInput ToInput(string? name, Guid? leadBotId, List<Guid> botIds)
    {
        if (leadBotId is { } lead && !botIds.Contains(lead))
        {
            botIds.Add(lead);
        }

        return new GroupInput((name ?? "").Trim(), leadBotId, botIds);
    }

    private Task<SpaceInfo?> CurrentSpaceInfoAsync(CancellationToken cancellationToken) =>
        BotSpaces.CurrentSpaceAsync(api, Request, cancellationToken);
}
