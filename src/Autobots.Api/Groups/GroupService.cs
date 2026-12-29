using Autobots.Api.Chats;
using Autobots.Auth;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Api.Groups;

public sealed record GroupDto(string Id, string Name, string? LeadBotId, IReadOnlyList<string> BotIds, DateTimeOffset CreatedAt);

public sealed record GroupRequest(string? Name, Guid? LeadBotId, List<Guid>? BotIds);

internal sealed class GroupService(AutobotsDbContext db, AttachmentStore files, ISignalPublisher signals)
{
    public const int MaxName = 80;

    public async Task<List<GroupDto>> ListAsync(Guid spaceId, CancellationToken ct)
    {
        var groups = await db.BotGroups.Where(g => g.SpaceId == spaceId).OrderBy(g => g.Name).ThenBy(g => g.CreatedAt).ToListAsync(ct);
        var groupIds = groups.Select(g => g.Id).ToList();
        var members = await (from m in db.BotGroupMembers
                             join b in db.Bots on m.BotId equals b.Id
                             where groupIds.Contains(m.GroupId) && b.ArchivedAt == null
                             orderby b.Name
                             select new { m.GroupId, m.BotId }).ToListAsync(ct);
        var byGroup = members.ToLookup(m => m.GroupId, m => m.BotId.ToString());
        return groups.Select(g => ToDto(g, byGroup[g.Id].ToList())).ToList();
    }

    public async Task<GroupDto> GetAsync(Guid spaceId, Guid groupId, CancellationToken ct) =>
        await ToDtoAsync(await FindAsync(spaceId, groupId, ct), ct);

    public async Task<GroupDto> CreateAsync(Guid spaceId, GroupRequest request, CancellationToken ct)
    {
        var (name, botIds) = await ValidateAsync(spaceId, request, excludeGroupId: null, ct);
        var group = new BotGroup { SpaceId = spaceId, Name = name, LeadBotId = request.LeadBotId };
        db.BotGroups.Add(group);
        foreach (var botId in botIds)
        {
            db.BotGroupMembers.Add(new BotGroupMember { GroupId = group.Id, BotId = botId });
        }

        await db.SaveChangesAsync(ct);
        return await ToDtoAsync(group, ct);
    }

    public async Task<GroupDto> UpdateAsync(Guid spaceId, Guid groupId, GroupRequest request, CancellationToken ct)
    {
        var group = await FindAsync(spaceId, groupId, ct);
        var (name, botIds) = await ValidateAsync(spaceId, request, excludeGroupId: groupId, ct);
        group.Name = name;
        group.LeadBotId = request.LeadBotId;
        var existing = await db.BotGroupMembers.Where(m => m.GroupId == groupId).ToListAsync(ct);
        db.BotGroupMembers.RemoveRange(existing);
        foreach (var botId in botIds)
        {
            db.BotGroupMembers.Add(new BotGroupMember { GroupId = groupId, BotId = botId });
        }

        await db.SaveChangesAsync(ct);
        return await ToDtoAsync(group, ct);
    }

    /// <summary>Deletes a group with its chats and the files of their attachments. Only an admin may call it.</summary>
    public async Task DeleteAsync(Guid spaceId, Guid groupId, CancellationToken ct)
    {
        var group = await db.BotGroups.FirstOrDefaultAsync(g => g.Id == groupId && g.SpaceId == spaceId, ct)
            ?? throw new NotFoundException("This group does not exist.");
        var keys = await (from a in db.Attachments
                          join m in db.Messages on a.MessageId equals m.Id
                          join t in db.Threads on m.ThreadId equals t.Id
                          where t.GroupId == groupId
                          select a.StorageKey).ToListAsync(ct);
        var accounts = await db.Threads.Where(t => t.GroupId == groupId).Select(t => t.AccountId).Distinct().ToListAsync(ct);
        db.BotGroups.Remove(group);
        await db.SaveChangesAsync(ct);
        await files.DeleteQuietlyAsync(keys);
        foreach (var accountId in accounts)
        {
            await signals.PublishAsync(ChatTopics.Threads(spaceId, accountId), ct);
        }
    }

    private async Task<BotGroup> FindAsync(Guid spaceId, Guid groupId, CancellationToken ct) =>
        await db.BotGroups.FirstOrDefaultAsync(g => g.Id == groupId && g.SpaceId == spaceId, ct)
        ?? throw new NotFoundException("This group does not exist.");

    private async Task<GroupDto> ToDtoAsync(BotGroup botGroup, CancellationToken ct)
    {
        var botIds = await (from m in db.BotGroupMembers
                            join b in db.Bots on m.BotId equals b.Id
                            where m.GroupId == botGroup.Id && b.ArchivedAt == null
                            orderby b.Name
                            select b.Id.ToString()).ToListAsync(ct);
        return ToDto(botGroup, botIds);
    }

    private static GroupDto ToDto(BotGroup group, IReadOnlyList<string> botIds) =>
        new(group.Id.ToString(), group.Name, group.LeadBotId?.ToString(), botIds, group.CreatedAt);

    private async Task<(string Name, List<Guid> BotIds)> ValidateAsync(Guid spaceId, GroupRequest request, Guid? excludeGroupId, CancellationToken ct)
    {
        var name = request.Name?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            throw new InvalidRequestException("A group needs a name.");
        }

        if (name.Length > MaxName)
        {
            throw new InvalidRequestException($"The name has at most {MaxName} characters.");
        }

        var botIds = request.BotIds?.Distinct().ToList() ?? [];
        if (botIds.Count < 2)
        {
            throw new InvalidRequestException("A group needs at least two bots.");
        }

        if (await db.Bots.CountAsync(b => botIds.Contains(b.Id) && b.SpaceId == spaceId && b.ArchivedAt == null, ct) != botIds.Count)
        {
            throw new InvalidRequestException("This bot is not in the space.");
        }

        if (request.LeadBotId is not { } leadId || !botIds.Contains(leadId))
        {
            throw new InvalidRequestException("Choose a lead from the bots of the group.");
        }

        var existing = await db.BotGroups.Where(g => g.SpaceId == spaceId).Select(g => new { g.Id, g.Name }).ToListAsync(ct);
        if (existing.Any(g => g.Id != excludeGroupId && string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ConflictException("A group with this name exists.");
        }

        return (name, botIds);
    }
}
