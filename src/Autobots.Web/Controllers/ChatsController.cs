using Autobots.Web.Models;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace Autobots.Web.Controllers;

public sealed class ChatsController(IApiClient api, IBotApiClient bots, IChatApiClient chats, IGroupApiClient groups) : Controller
{
    private const int MaxFiles = 10;

    [HttpGet("/chats")]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        if (await CurrentAsync(cancellationToken) is not { } here)
        {
            return Redirect("/sign-in");
        }
        var space = here.Space;


        var botNames = await BotNamesAsync(space, cancellationToken);
        var groupNames = await GroupNamesAsync(space, cancellationToken);
        var rows = (await chats.ListThreadsAsync(space, cancellationToken))
            .Select(t => new ChatRow(t, NameOf(botNames, groupNames, t)))
            .ToList();
        ViewData["SignedIn"] = true;
        ViewData["Title"] = "Chats";
        return View(new ChatListPage(rows, $"threads:{space:D}:{here.Account:D}"));
    }

    [HttpPost("/chats")]
    public async Task<IActionResult> Start(Guid? botId, Guid? groupId, CancellationToken cancellationToken)
    {
        if (await CurrentAsync(cancellationToken) is not { } here)
        {
            return Redirect("/sign-in");
        }
        var space = here.Space;


        var result = await chats.CreateThreadAsync(space, botId, groupId, cancellationToken);
        return result.Thread is { } thread ? Redirect($"/chats/{thread.Id}") : Redirect("/chats");
    }

    [HttpGet("/chats/{id:guid}")]
    public async Task<IActionResult> Thread(Guid id, bool embed, CancellationToken cancellationToken)
    {
        if (await CurrentAsync(cancellationToken) is not { } here)
        {
            return Redirect("/sign-in");
        }
        var space = here.Space;


        var thread = await chats.GetThreadAsync(space, id, cancellationToken);
        if (thread.Thread is null || await chats.ListMessagesAsync(space, id, cancellationToken) is not { } messages)
        {
            return NotFound();
        }

        var botList = await bots.ListAsync(space, cancellationToken);
        var botLookup = botList.ToDictionary(b => b.Id, b => b);
        var groupList = await groups.ListAsync(space, cancellationToken);
        var bot = botList.FirstOrDefault(b => b.Id == thread.Thread.BotId);
        var name = NameOf(botLookup.ToDictionary(pair => pair.Key, pair => pair.Value.Name), groupList.ToDictionary(g => g.Id, g => g.Name), thread.Thread);
        var run = await chats.GetRunAsync(space, id, cancellationToken);
        var group = thread.Thread.GroupId is { } groupId ? groupList.FirstOrDefault(g => g.Id == groupId) : null;
        var groupBots = group?.BotIds.Select(botId => botLookup.GetValueOrDefault(botId)).OfType<BotInfo>().ToList() ?? [];
        ViewData["SignedIn"] = true;
        ViewData["Title"] = name;
        // The page view shows the chat below the page in a frame, without the bar of the app.
        ViewData["Embed"] = embed;
        return View(new ChatPage(id, name, new MessageListModel(id, name, messages, run, thread.Thread.GroupId is not null ? botLookup : null), $"thread:{id:D}", thread.Thread.Title, thread.Thread.BotId, bot?.Color, bot?.Description ?? "", thread.Thread.GroupId, groupBots, group?.LeadBotId));
    }

    /// <summary>The message list as an HTML fragment. The page reads it again after each signal.</summary>
    [HttpGet("/chats/{id:guid}/messages")]
    public async Task<IActionResult> Messages(Guid id, CancellationToken cancellationToken)
    {
        if (await CurrentAsync(cancellationToken) is not { } here)
        {
            return Unauthorized();
        }
        var space = here.Space;


        var thread = await chats.GetThreadAsync(space, id, cancellationToken);
        if (thread.Thread is null || await chats.ListMessagesAsync(space, id, cancellationToken) is not { } messages)
        {
            return NotFound();
        }

        var botLookup = (await bots.ListAsync(space, cancellationToken)).ToDictionary(b => b.Id, b => b);
        var name = NameOf(botLookup.ToDictionary(pair => pair.Key, pair => pair.Value.Name), await GroupNamesAsync(space, cancellationToken), thread.Thread);
        var run = await chats.GetRunAsync(space, id, cancellationToken);
        Response.Headers.CacheControl = "no-store";
        // The name can arrive after the reply. The page shows it from this header, without a new load.
        if (thread.Thread.Title is { Length: > 0 } title)
        {
            Response.Headers["X-Chat-Title"] = Uri.EscapeDataString(title);
        }
        return PartialView("_Messages", new MessageListModel(id, name, messages, run, thread.Thread.GroupId is not null ? botLookup : null));
    }

    /// <summary>Gives a chat a name. The person returns to the page where the menu opened.</summary>
    [HttpPost("/chats/{id:guid}/rename")]
    public async Task<IActionResult> Rename(Guid id, string? title, string? returnUrl, CancellationToken cancellationToken)
    {
        if (await CurrentAsync(cancellationToken) is not { } here)
        {
            return Redirect("/sign-in");
        }

        var result = await chats.RenameThreadAsync(here.Space, id, title ?? "", cancellationToken);
        return result.Missing ? NotFound() : LocalRedirect(ReturnTo(returnUrl, null));
    }

    [HttpPost("/chats/{id:guid}/delete")]
    public async Task<IActionResult> Delete(Guid id, string? returnUrl, CancellationToken cancellationToken)
    {
        if (await CurrentAsync(cancellationToken) is not { } here)
        {
            return Redirect("/sign-in");
        }

        return await chats.DeleteThreadAsync(here.Space, id, cancellationToken) ? LocalRedirect(ReturnTo(returnUrl, id)) : NotFound();
    }

    /// <summary>The chat as a Markdown file.</summary>
    [HttpGet("/chats/{id:guid}/export")]
    public async Task<IActionResult> Export(Guid id, CancellationToken cancellationToken)
    {
        if (await CurrentAsync(cancellationToken) is not { } here)
        {
            return Unauthorized();
        }

        var thread = await chats.GetThreadAsync(here.Space, id, cancellationToken);
        if (thread.Thread is null || await chats.ListMessagesAsync(here.Space, id, cancellationToken) is not { } messages)
        {
            return NotFound();
        }

        var botLookup = (await bots.ListAsync(here.Space, cancellationToken)).ToDictionary(b => b.Id, b => b);
        var bot = NameOf(botLookup.ToDictionary(pair => pair.Key, pair => pair.Value.Name), await GroupNamesAsync(here.Space, cancellationToken), thread.Thread);
        var title = thread.Thread.Label is { Length: > 0 } label ? label : bot;
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(System.Text.Encoding.UTF8.GetBytes(ChatMarkdownExport.Build(title, bot, messages, thread.Thread.GroupId is not null ? botLookup : null)), "text/markdown; charset=utf-8", ChatMarkdownExport.FileName(title));
    }

    /// <summary>Stops the reply that is running in a chat.</summary>
    [HttpPost("/chats/{id:guid}/run/stop")]
    public async Task<IActionResult> Stop(Guid id, CancellationToken cancellationToken)
    {
        if (await CurrentAsync(cancellationToken) is not { } here)
        {
            return Unauthorized();
        }

        return await chats.StopRunAsync(here.Space, id, cancellationToken) ? NoContent() : NotFound();
    }

    /// <summary>Approves or denies a tool call of the bot. The chat page reads the messages again after the signal.</summary>
    [HttpPost("/chats/{id:guid}/approvals/{approvalId:guid}/{decision:regex(^(approve|deny)$)}")]
    public async Task<IActionResult> Decide(Guid id, Guid approvalId, string decision, CancellationToken cancellationToken)
    {
        if (await CurrentAsync(cancellationToken) is not { } here)
        {
            return Unauthorized();
        }

        return await chats.DecideApprovalAsync(here.Space, approvalId, decision == "approve", cancellationToken) ? NoContent() : NotFound();
    }

    [HttpPost("/chats/{id:guid}/messages")]
    [RequestSizeLimit(300L * 1024 * 1024)]
    public async Task<IActionResult> Send(Guid id, string? text, string? nonce, List<IFormFile>? files, CancellationToken cancellationToken)
    {
        if (await CurrentAsync(cancellationToken) is not { } here)
        {
            return Unauthorized();
        }
        var space = here.Space;


        var picked = (files ?? []).Where(f => f.Length > 0).ToList();
        if (picked.Count > MaxFiles)
        {
            return BadRequest(new { error = $"A message has at most {MaxFiles} files." });
        }

        var uploads = new List<UploadFile>();
        try
        {
            foreach (var file in picked)
            {
                uploads.Add(new UploadFile(file.FileName, file.ContentType, file.OpenReadStream()));
            }

            var result = await chats.SendAsync(space, id, text ?? "", nonce, uploads, cancellationToken);
            if (result.Missing)
            {
                return NotFound();
            }

            return result.Succeeded ? NoContent() : BadRequest(new { error = result.Error });
        }
        finally
        {
            foreach (var upload in uploads)
            {
                await upload.Content.DisposeAsync();
            }
        }
    }

    [HttpGet("/chats/{id:guid}/files/{attachmentId:guid}")]
    public async Task<IActionResult> Download(Guid id, Guid attachmentId, CancellationToken cancellationToken)
    {
        if (await CurrentAsync(cancellationToken) is not { } here)
        {
            return Unauthorized();
        }
        var space = here.Space;


        if (await chats.OpenAttachmentAsync(space, attachmentId, cancellationToken) is not { } file)
        {
            return NotFound();
        }

        Response.Headers.XContentTypeOptions = "nosniff";
        return File(file.Content, file.ContentType, file.FileName);
    }

    /// <summary>The page to show after a change: a local chat page, but not the page of a deleted chat.</summary>
    private string ReturnTo(string? returnUrl, Guid? deleted) =>
        returnUrl is { Length: > 0 } && Url.IsLocalUrl(returnUrl) && returnUrl.StartsWith("/chats", StringComparison.Ordinal)
            && (deleted is not { } gone || !returnUrl.Contains(gone.ToString(), StringComparison.OrdinalIgnoreCase))
            ? returnUrl
            : "/chats";

    private sealed record Here(Guid Account, Guid Space);

    private async Task<Here?> CurrentAsync(CancellationToken cancellationToken)
    {
        var me = await api.GetMeAsync(cancellationToken);
        var space = me is null ? null : await BotSpaces.CurrentAsync(api, Request, cancellationToken);
        return me is not null && space is { } id ? new Here(me.Id, id) : null;
    }

    private async Task<Dictionary<Guid, string>> BotNamesAsync(Guid space, CancellationToken cancellationToken) =>
        (await bots.ListAsync(space, cancellationToken)).ToDictionary(b => b.Id, b => b.Name);

    private async Task<Dictionary<Guid, string>> GroupNamesAsync(Guid space, CancellationToken cancellationToken) =>
        (await groups.ListAsync(space, cancellationToken)).ToDictionary(g => g.Id, g => g.Name);

    private static string NameOf(Dictionary<Guid, string> botNames, Dictionary<Guid, string> groupNames, ThreadInfo thread) =>
        thread.GroupId is { } groupId && groupNames.TryGetValue(groupId, out var groupName)
            ? groupName
            : thread.BotId is { } botId && botNames.TryGetValue(botId, out var botName) ? botName : "Chat";
}
