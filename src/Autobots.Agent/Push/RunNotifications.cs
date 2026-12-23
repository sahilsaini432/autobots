using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json.Linq;

namespace Autobots.Agent.Push;

/// <summary>Makes the push for a run that ended or that waits for an approval.</summary>
public static class RunNotifications
{
    private const int MaxBody = 140;

    /// <summary>A push for the reply of a run. A run of a routine gives a routine push.</summary>
    public static async Task<(PushKind Kind, PushNote Note)?> ReplyAsync(AutobotsDbContext db, Guid threadId, Guid runId, CancellationToken cancellationToken)
    {
        var thread = await db.Threads.AsNoTracking().FirstOrDefaultAsync(t => t.Id == threadId, cancellationToken);
        var run = await db.Runs.AsNoTracking().FirstOrDefaultAsync(r => r.Id == runId, cancellationToken);
        if (thread is null || run is null)
        {
            return null;
        }

        // A group chat waits for the other runs of the chat before it pushes the reply.
        if (thread.GroupId is not null && await db.Runs.AsNoTracking().AnyAsync(r => r.ThreadId == threadId && r.Id != runId && (r.Status == RunStatus.Queued || r.Status == RunStatus.Running || r.Status == RunStatus.Waiting), cancellationToken))
        {
            return null;
        }

        var name = await BotNameAsync(db, run.BotId, cancellationToken);
        var blocks = await db.Messages.AsNoTracking()
            .Where(m => m.ThreadId == threadId && m.RunId == runId && m.Role == "bot")
            .OrderByDescending(m => m.Seq)
            .Select(m => m.Blocks)
            .FirstOrDefaultAsync(cancellationToken);
        var text = string.Join(" ", (blocks ?? []).OfType<JObject>().Where(b => (string?)b["type"] == "text").Select(b => (string?)b["text"])).Trim();
        var body = text.Length == 0 ? "Replied." : text.Length <= MaxBody ? text : text[..(MaxBody - 1)].TrimEnd() + "…";
        var kind = run.RoutineId is null ? PushKind.Reply : PushKind.Routine;
        return (kind, new PushNote(name, body, $"/chats/{threadId:D}", $"thread-{threadId:N}"));
    }

    /// <summary>A push that asks the person to decide on a tool call.</summary>
    public static async Task<PushNote?> ApprovalAsync(AutobotsDbContext db, Guid threadId, Guid runId, CancellationToken cancellationToken)
    {
        var thread = await db.Threads.AsNoTracking().FirstOrDefaultAsync(t => t.Id == threadId, cancellationToken);
        var tool = await db.Approvals.AsNoTracking().Where(x => x.RunId == runId && x.Status == "pending").Select(x => x.ToolName).FirstOrDefaultAsync(cancellationToken);
        if (thread is null || tool is null)
        {
            return null;
        }

        var botId = await db.Runs.AsNoTracking().Where(r => r.Id == runId).Select(r => (Guid?)r.BotId).FirstOrDefaultAsync(cancellationToken);
        var name = await BotNameAsync(db, botId, cancellationToken);
        return new PushNote(name, $"Asks to use {tool}. Allow or deny it in the chat.", $"/chats/{threadId:D}", $"thread-{threadId:N}");
    }

    private static async Task<string> BotNameAsync(AutobotsDbContext db, Guid? botId, CancellationToken cancellationToken) =>
        await db.Bots.AsNoTracking().Where(b => b.Id == botId).Select(b => b.Name).FirstOrDefaultAsync(cancellationToken) ?? "Bot";
}
