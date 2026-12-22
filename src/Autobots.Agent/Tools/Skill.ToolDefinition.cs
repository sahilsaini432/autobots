using System.Text;
using Autobots.Data.Entities;
using Newtonsoft.Json.Linq;

namespace Autobots.Agent.Tools;

public static class LoadSkillDefinition
{
    public const string Name = "load_skill";

    /// <summary>The definition lists the skills of the bot. It changes only when a skill of the bot changes.</summary>
    public static ToolDefinition For(IEnumerable<(string Name, string Description)> skills)
    {
        var text = new StringBuilder(
            "Load a skill: written steps for a task. When a task matches a skill below, load it before you start, then follow it.\nSkills:");
        foreach (var (name, description) in skills)
        {
            text.Append("\n- ").Append(name);
            if (!string.IsNullOrWhiteSpace(description))
            {
                text.Append(": ").Append(description.Trim());
            }
        }

        return new ToolDefinition(
            Name,
            text.ToString(),
            """
            {
              "type": "object",
              "properties": {
                "name": { "type": "string", "description": "The name of the skill." }
              },
              "required": ["name"]
            }
            """);
    }

    /// <summary>Returns the steps and the file paths for a skill on a computer. The file content stays on the computer.</summary>
    public static string ComputerText(Skill skill, string slug)
    {
        var paths = skill.Files.OfType<JObject>().Select(f => (string?)f["path"] ?? "file").ToList();
        if (!paths.Contains("SKILL.md", StringComparer.Ordinal))
        {
            paths.Insert(0, "SKILL.md");
        }

        var text = new StringBuilder();
        text.Append("# Skill: ").AppendLine(skill.Name).AppendLine().AppendLine(skill.Instructions.Trim());
        text.AppendLine().AppendLine("Files:");
        foreach (var path in paths)
        {
            text.Append("- ").AppendLine(path);
        }

        text.AppendLine().Append($"The files are in ~/.agents/skills/{slug} on your computer.");
        return text.ToString().Trim();
    }
}
