using System.Text;
using Autobots.Agent.Computers;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;

namespace Autobots.Agent.Tools;

/// <summary>Gives <c>load_skill</c> to a bot with attached skills. A bot without skills does not see the tool.</summary>
public sealed class SkillToolSource(IServiceScopeFactory scopes) : IBotToolSource
{
    public async Task<IReadOnlyList<ITool>> ToolsAsync(Guid botId, bool forRun, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var skills = await db.BotSkills.Where(b => b.BotId == botId)
            .Join(db.Skills, b => b.SkillId, s => s.Id, (_, s) => new { s.Name, s.Description })
            .OrderBy(s => s.Name)
            .ToListAsync(cancellationToken);
        return skills.Count == 0 ? [] : [new LoadSkillTool(LoadSkillDefinition.For(skills.Select(s => (s.Name, s.Description))))];
    }
}

/// <summary>Returns the instructions and the files of one attached skill.</summary>
public sealed class LoadSkillTool(ToolDefinition definition) : ITool
{
    /// <summary>The most characters of skill files that one call returns.</summary>
    public const int MaxFileChars = 100_000;

    public ToolDefinition Definition => definition;

    public bool IsAvailable => true;

    public async Task<ToolOutput> RunAsync(JObject arguments, ToolContext context, CancellationToken cancellationToken)
    {
        var name = ((string?)arguments["name"])?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            throw new ToolInputException("Give the name of the skill.");
        }

        var db = context.Services.GetRequiredService<AutobotsDbContext>();
        var skill = await db.BotSkills.Where(b => b.BotId == context.BotId)
            .Join(db.Skills, b => b.SkillId, s => s.Id, (_, s) => s)
            .AsNoTracking()
            .FirstOrDefaultAsync(s => EF.Functions.ILike(s.Name, LikePattern.Escape(name)), cancellationToken)
            ?? throw new ToolInputException($"The bot has no skill with the name {name}.");
        var usesComputer = await db.Bots.AsNoTracking().Where(b => b.Id == context.BotId).Select(b => b.UsesComputer).FirstOrDefaultAsync(cancellationToken);
        var host = context.Services.GetService<SandboxHost>();
        if (usesComputer && host?.Provider is not null)
        {
            var slugs = await context.Services.GetRequiredService<ComputerSetup>().SlugsForBotAsync(context.BotId, cancellationToken);
            var slug = slugs.TryGetValue(skill.Id, out var found) ? found : ComputerSetup.Slugs([(skill.Id, skill.Name, skill.CreatedAt)])[skill.Id];
            return LoadSkillDefinition.ComputerText(skill, slug);
        }

        return TextOf(skill);
    }

    public static string TextOf(Skill skill)
    {
        var text = new StringBuilder();
        text.Append("# Skill: ").AppendLine(skill.Name).AppendLine().AppendLine(skill.Instructions.Trim());
        var budget = MaxFileChars;
        foreach (var file in skill.Files.OfType<JObject>())
        {
            var path = (string?)file["path"] ?? "file";
            if (path == "SKILL.md")
            {
                continue;
            }

            var content = (string?)file["content"] ?? "";
            text.AppendLine().Append("## File: ").AppendLine(path);
            if (file["encoding"] is not null)
            {
                text.AppendLine("[binary file, not shown]");
                continue;
            }

            if (content.Length > budget)
            {
                text.AppendLine(content[..budget]).AppendLine("[the rest of the files is not shown: they are too long]");
                break;
            }

            text.AppendLine(content);
            budget -= content.Length;
        }

        return text.ToString().Trim();
    }
}
