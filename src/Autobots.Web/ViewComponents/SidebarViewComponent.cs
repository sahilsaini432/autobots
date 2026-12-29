using Autobots.Web.Controllers;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace Autobots.Web.ViewComponents;

/// <param name="Open">The sidebar shows the chats of the bot under it.</param>
public sealed record RosterBot(BotInfo Bot, IReadOnlyList<ThreadInfo> Chats, bool Open);

/// <param name="Open">The sidebar shows the chats of the group under it.</param>
public sealed record RosterGroup(GroupInfo Group, IReadOnlyList<ThreadInfo> Chats, bool Open);

/// <param name="Chats">Recent chats that have no bot or group in the roster.</param>
/// <param name="ShowGroups">The space has two or more bots or a group, so the Groups section shows.</param>
public sealed record SidebarModel(IReadOnlyList<RosterBot> Bots, IReadOnlyList<ThreadInfo> Chats, IReadOnlyList<RosterGroup> Groups, bool ShowGroups);

/// <summary>The roster of the sidebar: each bot and group of the current space with its newest chats.</summary>
public sealed class SidebarViewComponent(IApiClient api, IBotApiClient bots, IChatApiClient chats, IGroupApiClient groups) : ViewComponent
{
    /// <summary>The bots and groups that the person opened in the sidebar, as ids with a dot between them. The page script writes it.</summary>
    public const string OpenCookie = "sidebar-open";

    private const int ChatsPerBot = 3;
    private const int OtherChats = 5;

    public async Task<IViewComponentResult> InvokeAsync()
    {
        var token = HttpContext.RequestAborted;
        if (BotSpaces.Pick(await api.GetSpacesAsync(token), Request) is not { } space)
        {
            return View(new SidebarModel([], [], [], false));
        }

        var botList = await bots.ListAsync(space, token);
        var groupList = await groups.ListAsync(space, token);
        var threads = (await chats.ListThreadsAsync(space, token)).OrderByDescending(t => t.LastMessageAt).ToList();
        var path = Request.Path.Value ?? "";
        var opened = (Request.Cookies[OpenCookie] ?? "").Split('.').Select(id => Guid.TryParse(id, out var parsed) ? parsed : Guid.Empty).ToHashSet();
        // The bot or group of the open chat or of its settings page always shows its chats.
        var current = threads.FirstOrDefault(t => path.StartsWith($"/chats/{t.Id}", StringComparison.OrdinalIgnoreCase));
        var roster = botList.Select(b => new RosterBot(
            b,
            [.. threads.Where(t => t.BotId == b.Id).Take(ChatsPerBot)],
            opened.Contains(b.Id) || current?.BotId == b.Id || path.StartsWith($"/bots/{b.Id}", StringComparison.OrdinalIgnoreCase))).ToList();
        var groupRoster = groupList.Select(g => new RosterGroup(
            g,
            [.. threads.Where(t => t.GroupId == g.Id).Take(ChatsPerBot)],
            opened.Contains(g.Id) || current?.GroupId == g.Id || path.StartsWith($"/groups/{g.Id}", StringComparison.OrdinalIgnoreCase))).ToList();
        var knownBots = botList.Select(b => (Guid?)b.Id).ToHashSet();
        var knownGroups = groupList.Select(g => (Guid?)g.Id).ToHashSet();
        var other = threads.Where(t => !knownBots.Contains(t.BotId) && !knownGroups.Contains(t.GroupId)).Take(OtherChats).ToList();
        return View(new SidebarModel(roster, other, groupRoster, botList.Count >= 2 || groupList.Count > 0));
    }
}
