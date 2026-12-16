using System.Text;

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
}
