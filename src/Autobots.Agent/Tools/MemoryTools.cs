using System.Text;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;

namespace Autobots.Agent.Tools;

/// <summary>
/// The facts that a bot can see: its own facts and the shared facts of its space. The run, the memory tools and the
/// memory API read them the same way.
/// </summary>
public static class MemoryFacts
{
    /// <summary>The most facts that a search or the recall of a run returns.</summary>
    public const int MaxFacts = 50;

    /// <summary>The most characters of one fact.</summary>
    public const int MaxChars = 1000;

    public static IQueryable<MemoryEntry> VisibleTo(AutobotsDbContext db, Guid spaceId, Guid botId) =>
        db.MemoryEntries.Where(m => m.SpaceId == spaceId && (m.BotId == null || m.BotId == botId));

    /// <summary>The newest facts first.</summary>
    public static Task<List<MemoryEntry>> NewestAsync(AutobotsDbContext db, Guid spaceId, Guid botId, CancellationToken cancellationToken) =>
        VisibleTo(db, spaceId, botId).OrderByDescending(m => m.CreatedAt).Take(MaxFacts).ToListAsync(cancellationToken);

    /// <summary>
    /// Finds facts by their words, best match first. A fact that has none of the words but contains the query as text
    /// (for example part of a word) also matches.
    /// </summary>
    public static async Task<List<MemoryEntry>> SearchAsync(AutobotsDbContext db, Guid spaceId, Guid botId, string query, CancellationToken cancellationToken)
    {
        var visible = VisibleTo(db, spaceId, botId);
        var byWords = await visible
            .Where(m => EF.Functions.ToTsVector("simple", m.Content).Matches(EF.Functions.WebSearchToTsQuery("simple", query)))
            .OrderByDescending(m => EF.Functions.ToTsVector("simple", m.Content).Rank(EF.Functions.WebSearchToTsQuery("simple", query)))
            .ThenByDescending(m => m.CreatedAt)
            .Take(MaxFacts)
            .ToListAsync(cancellationToken);
        if (byWords.Count >= MaxFacts)
        {
            return byWords;
        }

        var pattern = "%" + LikePattern.Escape(query) + "%";
        var found = byWords.Select(m => m.Id).ToList();
        var byText = await visible
            .Where(m => !found.Contains(m.Id) && EF.Functions.ILike(m.Content, pattern))
            .OrderByDescending(m => m.CreatedAt)
            .Take(MaxFacts - byWords.Count)
            .ToListAsync(cancellationToken);
        return [.. byWords, .. byText];
    }

    /// <summary>
    /// Saves a fact. A null bot saves it for the whole space. A repeat of a saved fact (for example after a retry) adds no
    /// second row. Returns false when the same fact was already saved.
    /// </summary>
    public static async Task<bool> SaveAsync(AutobotsDbContext db, Guid spaceId, Guid? botId, string fact, CancellationToken cancellationToken)
    {
        if (await db.MemoryEntries.AnyAsync(m => m.SpaceId == spaceId && m.BotId == botId && m.Content == fact, cancellationToken))
        {
            return false;
        }

        db.MemoryEntries.Add(new MemoryEntry { SpaceId = spaceId, BotId = botId, Content = fact });
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public static string Validate(string? fact)
    {
        var text = fact?.Trim();
        return string.IsNullOrEmpty(text) || text.Length > MaxChars
            ? throw new ToolInputException($"The fact must have 1 to {MaxChars} characters.")
            : text;
    }

    public static string ListOf(IEnumerable<MemoryEntry> facts)
    {
        var text = new StringBuilder();
        foreach (var fact in facts)
        {
            text.Append("- ").AppendLine(fact.Content);
        }

        return text.ToString().Trim();
    }
}

/// <summary>Finds saved facts by their words.</summary>
public sealed class MemorySearchTool : ITool
{
    public ToolDefinition Definition => MemorySearchDefinition.Value;

    public bool IsAvailable => true;

    public async Task<ToolOutput> RunAsync(JObject arguments, ToolContext context, CancellationToken cancellationToken)
    {
        var query = ((string?)arguments["query"])?.Trim();
        if (string.IsNullOrEmpty(query))
        {
            throw new ToolInputException("Give the words to search for.");
        }

        var db = context.Services.GetRequiredService<AutobotsDbContext>();
        var facts = await MemoryFacts.SearchAsync(db, context.SpaceId, context.BotId, query, cancellationToken);
        return facts.Count == 0 ? "No saved fact matches." : MemoryFacts.ListOf(facts);
    }
}

/// <summary>Saves one fact for the bot, or for every bot of the space.</summary>
public sealed class MemoryWriteTool : ITool
{
    public ToolDefinition Definition => MemoryWriteDefinition.Value;

    public bool IsAvailable => true;

    public async Task<ToolOutput> RunAsync(JObject arguments, ToolContext context, CancellationToken cancellationToken)
    {
        var fact = MemoryFacts.Validate((string?)arguments["fact"]);
        var scope = ((string?)arguments["scope"])?.Trim().ToLowerInvariant() ?? "bot";
        if (scope is not ("bot" or "space"))
        {
            throw new ToolInputException("The scope must be bot or space.");
        }

        var db = context.Services.GetRequiredService<AutobotsDbContext>();
        await MemoryFacts.SaveAsync(db, context.SpaceId, scope == "space" ? null : context.BotId, fact, cancellationToken);
        return "Saved.";
    }
}

/// <summary>Deletes a saved fact that is no longer true.</summary>
public sealed class MemoryForgetTool : ITool
{
    public ToolDefinition Definition => MemoryForgetDefinition.Value;

    public bool IsAvailable => true;

    public async Task<ToolOutput> RunAsync(JObject arguments, ToolContext context, CancellationToken cancellationToken)
    {
        var fact = MemoryFacts.Validate((string?)arguments["fact"]);
        var db = context.Services.GetRequiredService<AutobotsDbContext>();
        var deleted = await MemoryFacts.VisibleTo(db, context.SpaceId, context.BotId)
            .Where(m => EF.Functions.ILike(m.Content, LikePattern.Escape(fact)))
            .ExecuteDeleteAsync(cancellationToken);
        return deleted == 0 ? "No saved fact has this text. Search first and give the exact text." : "Forgotten.";
    }
}
