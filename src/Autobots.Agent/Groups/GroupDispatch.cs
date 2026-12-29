using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json.Linq;

namespace Autobots.Agent.Groups;

public sealed record GroupMember(Guid Id, string Name, string Description);

public sealed record GroupRoster(Guid Id, string Name, Guid? LeadBotId, IReadOnlyList<GroupMember> Members);

/// <summary>Decides which bots start in a group chat. Each start runs inside the transaction of the caller.</summary>
public static class GroupDispatch
{
    /// <summary>Members are the bots of the group that are not archived, in ordinal order of the name. Null when the group is gone.</summary>
    public static async Task<GroupRoster?> LoadAsync(AutobotsDbContext db, Guid groupId, CancellationToken cancellationToken)
    {
        var group = await db.BotGroups.FirstOrDefaultAsync(g => g.Id == groupId, cancellationToken);
        if (group is null)
        {
            return null;
        }

        var members = await (from m in db.BotGroupMembers
                             where m.GroupId == groupId
                             join b in db.Bots on m.BotId equals b.Id
                             where b.ArchivedAt == null
                             select new GroupMember(b.Id, b.Name, b.Description)).ToListAsync(cancellationToken);
        members.Sort((x, y) => string.CompareOrdinal(x.Name, y.Name));
        return new GroupRoster(group.Id, group.Name, group.LeadBotId, members);
    }

    /// <summary>Returns the members tagged with <c>@Name</c> in <paramref name="text"/>, in order of first appearance.</summary>
    public static IReadOnlyList<GroupMember> Tagged(string text, IReadOnlyList<GroupMember> members)
    {
        if (string.IsNullOrEmpty(text) || members.Count == 0)
        {
            return [];
        }

        var found = new List<(int Position, int Order, GroupMember Member)>();
        var accepted = new List<(int Start, int Length)>();
        // The longest name first, so a shorter name does not win over a longer one.
        var ordered = members.Select((member, index) => (member, index)).OrderByDescending(x => x.member.Name.Length).ThenBy(x => x.index);
        foreach (var (member, index) in ordered)
        {
            if (member.Name.Length == 0)
            {
                continue;
            }

            var start = 0;
            while (true)
            {
                var at = text.IndexOf("@" + member.Name, start, StringComparison.OrdinalIgnoreCase);
                if (at < 0)
                {
                    break;
                }

                var beforeOk = at == 0 || !char.IsLetterOrDigit(text[at - 1]);
                var after = at + 1 + member.Name.Length;
                var afterOk = after >= text.Length || !char.IsLetterOrDigit(text[after]);
                if (beforeOk && afterOk && !accepted.Any(span => span.Start <= at && at < span.Start + span.Length && span.Length > member.Name.Length))
                {
                    found.Add((at, index, member));
                    accepted.Add((at, member.Name.Length));
                }

                start = at + 1;
            }
        }

        found.Sort((x, y) => x.Position != y.Position ? x.Position.CompareTo(y.Position) : x.Order.CompareTo(y.Order));
        var result = new List<GroupMember>();
        var seen = new HashSet<Guid>();
        foreach (var (_, _, member) in found)
        {
            if (seen.Add(member.Id))
            {
                result.Add(member);
            }
        }

        return result;
    }

    /// <summary>
    /// Starts the bots for a message from a person. A tag starts the tagged member. With no tag, the lead starts,
    /// or the first member when the group has no usable lead. Each method runs inside the transaction of the caller,
    /// after the caller locked the thread row. The caller calls <see cref="IRunWaker.Wake"/> for each id after the commit.
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> FromPersonAsync(AutobotsDbContext db, ChatThread thread, string text, RunOptions options, CancellationToken cancellationToken)
    {
        if (thread.GroupId is not { } groupId)
        {
            return [];
        }

        var roster = await LoadAsync(db, groupId, cancellationToken);
        if (roster is null || roster.Members.Count == 0)
        {
            return [];
        }

        var active = await db.Runs.AnyAsync(r => r.ThreadId == thread.Id
            && (r.Status == RunStatus.Queued || r.Status == RunStatus.Running || r.Status == RunStatus.Waiting), cancellationToken);
        if (!active)
        {
            // Old work does not come back after a new message from a person.
            var runs = await db.Runs.Where(r => r.ThreadId == thread.Id && r.AskedBy.Count > 0).ToListAsync(cancellationToken);
            foreach (var run in runs)
            {
                run.AskedBy = [];
            }

            await db.SaveChangesAsync(cancellationToken);
        }

        var targets = Tagged(text, roster.Members);
        if (targets.Count == 0)
        {
            if (PickLead(roster, excludeBotId: null) is { } lead)
            {
                targets = [lead];
            }
        }

        var ids = new List<Guid>();
        foreach (var target in targets)
        {
            if (await RunDispatch.AttachAsync(db, thread, target.Id, null, "message", options, cancellationToken) is { } id)
            {
                ids.Add(id);
            }
        }

        return ids;
    }

    /// <summary>
    /// Starts the bots for a message from a bot. The author expects no answer, so the new runs have no asker.
    /// With no tag, the lead starts, or the first other member when the lead is the author.
    /// Each method runs inside the transaction of the caller, after the caller locked the thread row.
    /// The caller calls <see cref="IRunWaker.Wake"/> for each id after the commit.
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> FromHandoffAsync(AutobotsDbContext db, ChatThread thread, Guid authorBotId, string text, RunOptions options, CancellationToken cancellationToken)
    {
        if (thread.GroupId is not { } groupId)
        {
            return [];
        }

        var roster = await LoadAsync(db, groupId, cancellationToken);
        if (roster is null || roster.Members.Count == 0)
        {
            return [];
        }

        var targets = Tagged(text, roster.Members).Where(m => m.Id != authorBotId).ToList();
        if (targets.Count == 0 && PickLead(roster, authorBotId) is { } lead)
        {
            targets = [lead];
        }

        return await StartBotsAsync(db, thread, targets, askerBotId: null, options, cancellationToken);
    }

    /// <summary>
    /// Starts the bots after a run ends. A tag starts the tagged member and answers it.
    /// With no tag, each bot in <c>AskedBy</c> of the run starts, then <c>AskedBy</c> is cleared.
    /// <paramref name="run"/> is tracked by <paramref name="db"/>. Each method runs inside the transaction of the caller,
    /// after the caller locked the thread row. The caller calls <see cref="IRunWaker.Wake"/> for each id after the commit.
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> FromCompletionAsync(AutobotsDbContext db, ChatThread thread, Run run, string text, RunOptions options, CancellationToken cancellationToken)
    {
        if (thread.GroupId is not { } groupId)
        {
            return [];
        }

        var roster = await LoadAsync(db, groupId, cancellationToken);
        if (roster is null || roster.Members.Count == 0)
        {
            return [];
        }

        List<GroupMember> targets;
        Guid? askerBotId;
        var tagged = Tagged(text, roster.Members).Where(m => m.Id != run.BotId).ToList();
        if (tagged.Count > 0)
        {
            // The tag is the answer to each tagged bot that waited for this run.
            run.AskedBy.RemoveAll(id => tagged.Any(m => m.Id == id));
            await db.SaveChangesAsync(cancellationToken);
            targets = tagged;
            askerBotId = run.BotId;
        }
        else
        {
            var askers = run.AskedBy.ToList();
            run.AskedBy.Clear();
            await db.SaveChangesAsync(cancellationToken);
            targets = askers.Where(id => id != run.BotId)
                .Select(id => roster.Members.FirstOrDefault(m => m.Id == id))
                .OfType<GroupMember>()
                .DistinctBy(m => m.Id)
                .ToList();
            askerBotId = null;
        }

        return await StartBotsAsync(db, thread, targets, askerBotId, options, cancellationToken);
    }

    private static async Task<IReadOnlyList<Guid>> StartBotsAsync(AutobotsDbContext db, ChatThread thread, IReadOnlyList<GroupMember> targets, Guid? askerBotId, RunOptions options, CancellationToken cancellationToken)
    {
        var ids = new List<Guid>();
        var count = await CountRepliesAsync(db, thread.Id, cancellationToken);
        var limitNoted = false;
        foreach (var target in targets)
        {
            var active = await db.Runs.AnyAsync(r => r.ThreadId == thread.Id && r.BotId == target.Id
                && (r.Status == RunStatus.Queued || r.Status == RunStatus.Running || r.Status == RunStatus.Waiting), cancellationToken);
            if (!active && count >= options.MaxGroupReplies)
            {
                if (!limitNoted)
                {
                    await AddLimitMessageAsync(db, thread, options, cancellationToken);
                    limitNoted = true;
                }

                break;
            }

            if (await RunDispatch.AttachAsync(db, thread, target.Id, askerBotId, "handoff", options, cancellationToken) is { } id)
            {
                ids.Add(id);
                count++;
            }
        }

        return ids;
    }

    private static GroupMember? PickLead(GroupRoster roster, Guid? excludeBotId) =>
        roster.LeadBotId is { } leadId
            ? roster.Members.FirstOrDefault(m => m.Id == leadId && m.Id != excludeBotId) ?? roster.Members.FirstOrDefault(m => m.Id != excludeBotId)
            : roster.Members.FirstOrDefault(m => m.Id != excludeBotId);

    private static async Task<int> CountRepliesAsync(AutobotsDbContext db, Guid threadId, CancellationToken cancellationToken)
    {
        var lastUserAt = await db.Messages.Where(m => m.ThreadId == threadId && m.Role == "user")
            .OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Seq)
            .Select(m => (DateTimeOffset?)m.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
        return lastUserAt is null
            ? await db.Runs.CountAsync(r => r.ThreadId == threadId, cancellationToken)
            : await db.Runs.CountAsync(r => r.ThreadId == threadId && r.CreatedAt > lastUserAt.Value, cancellationToken);
    }

    private static async Task AddLimitMessageAsync(AutobotsDbContext db, ChatThread thread, RunOptions options, CancellationToken cancellationToken)
    {
        var seq = (await db.Database
            .SqlQuery<int>($"UPDATE threads SET next_message_seq = next_message_seq + 1 WHERE id = {thread.Id} RETURNING next_message_seq - 1 AS \"Value\"")
            .ToListAsync(cancellationToken)).Single();
        db.Messages.Add(new Message
        {
            ThreadId = thread.Id,
            Seq = seq,
            Role = "system",
            Blocks = [new JObject { ["type"] = "text", ["text"] = $"The bots stopped after {options.MaxGroupReplies} replies without a message from you. Send a message to continue." }],
        });
        await db.SaveChangesAsync(cancellationToken);
    }
}
