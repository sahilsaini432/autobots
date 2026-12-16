using Autobots.Web.Controllers;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace Autobots.Web.ViewComponents;

public sealed record RosterBot(BotInfo Bot, IReadOnlyList<ThreadInfo> Chats);

/// <param name="Chats">Recent chats that have no bot in the roster.</param>
public sealed record SidebarModel(IReadOnlyList<RosterBot> Bots, IReadOnlyList<ThreadInfo> Chats);

/// <summary>The roster of the sidebar: each bot of the current space with its newest chats.</summary>
public sealed class SidebarViewComponent(IApiClient api, IBotApiClient bots, IChatApiClient chats) : ViewComponent
{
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
        var roster = botList.Select(b => new RosterBot(b, [.. threads.Where(t => t.BotId == b.Id).Take(ChatsPerBot)])).ToList();
        var known = botList.Select(b => (Guid?)b.Id).ToHashSet();
        return View(new SidebarModel(roster, [.. threads.Where(t => !known.Contains(t.BotId)).Take(OtherChats)]));
    }
}
