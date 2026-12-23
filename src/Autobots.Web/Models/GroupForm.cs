using Autobots.Web.Services;

namespace Autobots.Web.Models;

/// <summary>
/// Values that the group form shows. <see cref="GroupId"/> is null for a new group.
/// <see cref="Bots"/> are the bots of the space that the form offers. <see cref="BotIds"/> are the bots switched on.
/// <see cref="CanDelete"/> is true for an owner or an admin of the space.
/// </summary>
public sealed record GroupForm(
    Guid? GroupId, string Name, Guid? LeadBotId, IReadOnlyList<Guid> BotIds, IReadOnlyList<BotInfo> Bots,
    string? Error = null, bool CanDelete = false)
{
    public static GroupForm From(GroupInfo group, IReadOnlyList<BotInfo> bots, bool canDelete) =>
        new(group.Id, group.Name, group.LeadBotId, group.BotIds, bots, CanDelete: canDelete);
}
