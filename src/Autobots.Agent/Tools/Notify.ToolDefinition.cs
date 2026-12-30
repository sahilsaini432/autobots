namespace Autobots.Agent.Tools;

public static class NotifyDefinition
{
    public static readonly ToolDefinition Value = new(
        "notify",
        "Send a short message to the person through the direct messaging chat they selected in Autobots. " +
        "Use it when work is ready for review or you need their input. Include the relevant link and enough context for a reply.",
        """
        {
          "type": "object",
          "properties": {
            "message": { "type": "string", "description": "The message to send." }
          },
          "required": ["message"],
          "additionalProperties": false
        }
        """);
}
