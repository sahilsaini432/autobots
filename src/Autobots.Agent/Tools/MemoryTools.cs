using System.Text;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;

namespace Autobots.Agent.Tools;

/// <summary>Reads the facts of a bot. This is a first version: it lists the latest facts and has no search by meaning.</summary>
public sealed class MemoryReadTool : ITool
{
    public const int MaxFacts = 50;

    public ToolDefinition Definition => MemoryReadDefinition.Value;

    public bool IsAvailable => true;

    public async Task<ToolOutput> RunAsync(JObject arguments, ToolContext context, CancellationToken cancellationToken)
    {
        var db = context.Services.GetRequiredService<AutobotsDbContext>();
        var contains = ((string?)arguments["contains"])?.Trim();
        var query = db.MemoryEntries.Where(m => m.SpaceId == context.SpaceId && (m.BotId == null || m.BotId == context.BotId));
        if (!string.IsNullOrEmpty(contains))
        {
            query = query.Where(m => EF.Functions.ILike(m.Content, "%" + contains.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%"));
        }

        var facts = await query.OrderByDescending(m => m.CreatedAt).Take(MaxFacts).ToListAsync(cancellationToken);
        if (facts.Count == 0)
        {
            return "No facts are saved.";
        }

        var text = new StringBuilder();
        foreach (var fact in facts)
        {
            text.Append("- ").AppendLine(fact.Content);
        }

        return text.ToString().Trim();
    }
}

/// <summary>Saves one fact for a bot.</summary>
public sealed class MemoryWriteTool : ITool
{
    public const int MaxChars = 1000;

    public ToolDefinition Definition => MemoryWriteDefinition.Value;

    public bool IsAvailable => true;

    public async Task<ToolOutput> RunAsync(JObject arguments, ToolContext context, CancellationToken cancellationToken)
    {
        var fact = ((string?)arguments["fact"])?.Trim();
        if (string.IsNullOrEmpty(fact) || fact.Length > MaxChars)
        {
            throw new ToolInputException($"The fact must have 1 to {MaxChars} characters.");
        }

        var db = context.Services.GetRequiredService<AutobotsDbContext>();
        // A repeat of the same fact (for example after a retry) adds no second row.
        if (!await db.MemoryEntries.AnyAsync(m => m.SpaceId == context.SpaceId && m.BotId == context.BotId && m.Content == fact, cancellationToken))
        {
            db.MemoryEntries.Add(new MemoryEntry { SpaceId = context.SpaceId, BotId = context.BotId, Content = fact });
            await db.SaveChangesAsync(cancellationToken);
        }

        return "Saved.";
    }
}
