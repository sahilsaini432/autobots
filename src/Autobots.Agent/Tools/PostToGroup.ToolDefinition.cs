using System.Text;

namespace Autobots.Agent.Tools;

public static class PostToGroupDefinition
{
    public const string Name = "post_to_group";

    /// <summary>The definition lists the groups of the bot and the other bots in each group.</summary>
    public static ToolDefinition For(IEnumerable<(string Name, string? LeadName, IReadOnlyList<(string Name, string Description)> Others)> groups)
    {
        var text = new StringBuilder(
            "Open a new chat in a group of bots and hand work over to it. Put everything the group needs into the message, because the group cannot see this chat. Tag bots with @Name, or tag no one and the lead starts. You get no answer here. The work continues in the group chat.\nGroups:");
        foreach (var (name, leadName, others) in groups)
        {
            text.Append("\n- ").Append(name).Append(':');
            foreach (var (memberName, description) in others)
            {
                text.Append("\n  - ").Append(memberName);
                if (!string.IsNullOrWhiteSpace(description))
                {
                    text.Append(": ").Append(description.Trim());
                }

                if (leadName is not null && string.Equals(memberName, leadName, StringComparison.Ordinal))
                {
                    text.Append(" (lead)");
                }
            }
        }

        return new ToolDefinition(
            Name,
            text.ToString(),
            """
            {
              "type": "object",
              "properties": {
                "group": { "type": "string", "description": "The name of the group." },
                "title": { "type": "string", "description": "A short name for the chat." },
                "message": { "type": "string", "description": "The work for the group. Tag bots with @Name, or tag no one and the lead starts." }
              },
              "required": ["group", "title", "message"]
            }
            """);
    }
}
