using System.Security.Cryptography;
using System.Text;
using Autobots.Agent.Groups;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;

namespace Autobots.Agent.Tools;

/// <summary>Gives <c>post_to_group</c> to a bot that shares a group with another bot. A bot without such a group does not see the tool.</summary>
public sealed class GroupToolSource(IServiceScopeFactory scopes) : IBotToolSource
{
    public async Task<IReadOnlyList<ITool>> ToolsAsync(Guid botId, bool forRun, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var groups = await (from m in db.BotGroupMembers
                            where m.BotId == botId
                            join g in db.BotGroups on m.GroupId equals g.Id
                            select new { g.Id, g.Name, g.LeadBotId }).ToListAsync(cancellationToken);
        if (groups.Count == 0)
        {
            return [];
        }

        var groupIds = groups.Select(g => g.Id).ToList();
        var members = await (from m in db.BotGroupMembers
                             where groupIds.Contains(m.GroupId) && m.BotId != botId
                             join b in db.Bots on m.BotId equals b.Id
                             where b.ArchivedAt == null
                             select new { m.GroupId, b.Id, b.Name, b.Description }).ToListAsync(cancellationToken);

        var listed = new List<(string Name, string? LeadName, IReadOnlyList<(string Name, string Description)> Others)>();
        foreach (var group in groups.OrderBy(g => g.Name, StringComparer.Ordinal))
        {
            var others = members.Where(m => m.GroupId == group.Id)
                .OrderBy(m => m.Name, StringComparer.Ordinal)
                .Select(m => new { m.Id, m.Name, m.Description })
                .ToList();
            if (others.Count == 0)
            {
                continue;
            }

            string? leadName = null;
            foreach (var other in others)
            {
                if (other.Id == group.LeadBotId)
                {
                    leadName = other.Name;
                }
            }

            listed.Add((group.Name, leadName, others.Select(o => (o.Name, o.Description)).ToList()));
        }

        return listed.Count == 0 ? [] : [new PostToGroupTool(PostToGroupDefinition.For(listed))];
    }
}

/// <summary>Opens a new group chat and hands work over to the bots of the group.</summary>
public sealed class PostToGroupTool(ToolDefinition definition) : ITool
{
    /// <summary>The most characters of a title for a new group chat.</summary>
    public const int MaxTitle = 80;

    /// <summary>The most characters of a message for a new group chat.</summary>
    public const int MaxMessage = 20000;

    public ToolDefinition Definition => definition;

    public bool IsAvailable => true;

    public async Task<ToolOutput> RunAsync(JObject arguments, ToolContext context, CancellationToken cancellationToken)
    {
        var groupName = ((string?)arguments["group"])?.Trim();
        var title = ((string?)arguments["title"])?.Trim();
        var message = ((string?)arguments["message"])?.Trim();
        if (string.IsNullOrEmpty(groupName))
        {
            throw new ToolInputException("Give the name of the group.");
        }

        if (string.IsNullOrEmpty(title))
        {
            throw new ToolInputException("Give a title for the chat.");
        }

        if (string.IsNullOrEmpty(message))
        {
            throw new ToolInputException("Give a message for the group.");
        }

        if (title.Length > MaxTitle)
        {
            throw new ToolInputException($"A title has at most {MaxTitle} characters.");
        }

        if (message.Length > MaxMessage)
        {
            throw new ToolInputException($"A message has at most {MaxMessage} characters.");
        }

        var db = context.Services.GetRequiredService<AutobotsDbContext>();
        var currentGroupId = await db.Threads.AsNoTracking().Where(t => t.Id == context.ThreadId).Select(t => t.GroupId).FirstOrDefaultAsync(cancellationToken);
        if (currentGroupId is not null)
        {
            throw new ToolInputException("You are in a group chat already. Tag a bot here with @Name.");
        }

        var botGroups = await (from m in db.BotGroupMembers
                               where m.BotId == context.BotId
                               join g in db.BotGroups on m.GroupId equals g.Id
                               where g.SpaceId == context.SpaceId
                               select g).AsNoTracking().ToListAsync(cancellationToken);
        var group = botGroups.FirstOrDefault(g => string.Equals(g.Name, groupName, StringComparison.OrdinalIgnoreCase))
            ?? throw new ToolInputException($"You are not in a group with the name {groupName}.");

        var threadId = context.RunId == Guid.Empty ? Guid.NewGuid() : DeterministicId(context.RunId, context.CallId);
        var runOptions = context.Services.GetService<RunOptions>() ?? new RunOptions();
        var newRunIds = new List<Guid>();
        var startedNames = new List<string>();
        var duplicate = false;
        try
        {
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                newRunIds = [];
                startedNames = [];
                duplicate = false;
                await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
                if (await db.Threads.AnyAsync(t => t.Id == threadId, cancellationToken))
                {
                    duplicate = true;
                    await transaction.CommitAsync(cancellationToken);
                    return;
                }

                var thread = new ChatThread { Id = threadId, SpaceId = context.SpaceId, AccountId = context.AccountId, GroupId = group.Id, Title = title, NextMessageSeq = 1 };
                db.Threads.Add(thread);
                await db.SaveChangesAsync(cancellationToken);
                await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM threads WHERE id = {thread.Id} FOR UPDATE").ToListAsync(cancellationToken);
                db.Messages.Add(new Message
                {
                    ThreadId = thread.Id,
                    Seq = 0,
                    Role = "bot",
                    BotId = context.BotId,
                    Blocks = [new JObject { ["type"] = "text", ["text"] = message }],
                });
                await db.SaveChangesAsync(cancellationToken);
                newRunIds = [.. await GroupDispatch.FromHandoffAsync(db, thread, context.BotId, message, runOptions, cancellationToken)];
                startedNames = await NamesForRunsAsync(db, newRunIds, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            });
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            if (!await db.Threads.AnyAsync(t => t.Id == threadId, cancellationToken))
            {
                throw;
            }

            duplicate = true;
        }

        if (duplicate)
        {
            return await ExistingResultAsync(db, threadId, title, group.Name, cancellationToken);
        }

        var waker = context.Services.GetRequiredService<IRunWaker>();
        foreach (var runId in newRunIds)
        {
            waker.Wake(runId);
        }

        await new PostgresSignalPublisher(db).PublishAsync(ChatTopics.Threads(context.SpaceId, context.AccountId), CancellationToken.None);

        return ResultText(title, group.Name, startedNames);
    }

    private static Guid DeterministicId(Guid runId, string callId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{runId:D}:{callId}"));
        return new Guid(hash[..16]);
    }

    private static async Task<ToolOutput> ExistingResultAsync(AutobotsDbContext db, Guid threadId, string fallbackTitle, string fallbackGroup, CancellationToken cancellationToken)
    {
        var thread = await db.Threads.AsNoTracking().FirstAsync(t => t.Id == threadId, cancellationToken);
        var groupName = thread.GroupId is { } groupId
            ? await db.BotGroups.AsNoTracking().Where(g => g.Id == groupId).Select(g => g.Name).FirstOrDefaultAsync(cancellationToken) ?? fallbackGroup
            : fallbackGroup;
        var runIds = await db.Runs.AsNoTracking().Where(r => r.ThreadId == threadId && r.Trigger == "handoff")
            .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).Select(r => r.Id).ToListAsync(cancellationToken);
        return ResultText(thread.Title ?? fallbackTitle, groupName, await NamesForRunsAsync(db, runIds, cancellationToken));
    }

    private static async Task<List<string>> NamesForRunsAsync(AutobotsDbContext db, List<Guid> runIds, CancellationToken cancellationToken)
    {
        if (runIds.Count == 0)
        {
            return [];
        }

        var runs = await db.Runs.AsNoTracking().Where(r => runIds.Contains(r.Id)).OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).Select(r => r.BotId).ToListAsync(cancellationToken);
        var names = await db.Bots.AsNoTracking().Where(b => runs.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.Name, cancellationToken);
        return runs.Where(id => names.ContainsKey(id)).Select(id => names[id]).ToList();
    }

    private static ToolOutput ResultText(string title, string groupName, List<string> startedNames) =>
        startedNames.Count == 0
            ? new ToolOutput($"Opened the chat \"{title}\" in the group {groupName}.")
            : new ToolOutput($"Opened the chat \"{title}\" in the group {groupName}. {string.Join(", ", startedNames)} started.");
}
