using Autobots.Web.Controllers;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace Autobots.Web.ViewComponents;

/// <param name="Open">The sidebar shows the chats of the bot under it.</param>
public sealed record RosterBot(BotInfo Bot, IReadOnlyList<ThreadInfo> Chats, bool Open);

/// <param name="Chats">Recent chats that have no bot in the roster.</param>
public sealed record SidebarModel(IReadOnlyList<RosterBot> Bots, IReadOnlyList<ThreadInfo> Chats);

/// <summary>The roster of the sidebar: each bot of the current space with its newest chats.</summary>
public sealed class SidebarViewComponent(IApiClient api, IBotApiClient bots, IChatApiClient chats) : ViewComponent
{
    /// <summary>The bots that the person opened in the sidebar, as ids with a dot between them. The page script writes it.</summary>
    public const string OpenCookie = "sidebar-open";

    private const int ChatsPerBot = 3;
    private const int OtherChats = 5;

    public async Task<IViewComponentResult> InvokeAsync()
    {
        var token = HttpContext.RequestAborted;
        if (BotSpaces.Pick(await api.GetSpacesAsync(token), Request) is not { } space)
        {
            return View(new SidebarModel([], []));
        }

        var botList = await bots.ListAsync(space, token);
        var threads = (await chats.ListThreadsAsync(space, token)).OrderByDescending(t => t.LastMessageAt).ToList();
        var path = Request.Path.Value ?? "";
        var opened = (Request.Cookies[OpenCookie] ?? "").Split('.').Select(id => Guid.TryParse(id, out var parsed) ? parsed : Guid.Empty).ToHashSet();
        // The bot of the open chat or of its settings page always shows its chats.
        var current = threads.FirstOrDefault(t => path.StartsWith($"/chats/{t.Id}", StringComparison.OrdinalIgnoreCase))?.BotId;
        var roster = botList.Select(b => new RosterBot(
            b,
            [.. threads.Where(t => t.BotId == b.Id).Take(ChatsPerBot)],
            opened.Contains(b.Id) || current == b.Id || path.StartsWith($"/bots/{b.Id}", StringComparison.OrdinalIgnoreCase))).ToList();
        var known = botList.Select(b => (Guid?)b.Id).ToHashSet();
        return View(new SidebarModel(roster, [.. threads.Where(t => !known.Contains(t.BotId)).Take(OtherChats)]));
    }
}
