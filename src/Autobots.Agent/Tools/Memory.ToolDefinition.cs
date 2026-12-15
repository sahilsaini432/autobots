namespace Autobots.Agent.Tools;

public static class MemoryReadDefinition
{
    public static readonly ToolDefinition Value = new(
        "memory_read",
        "Read the facts that you saved before. Give a word to see only the facts that contain it.",
        """
        {
          "type": "object",
          "properties": {
            "contains": { "type": "string", "description": "Optional. Only facts with this text are returned." }
          }
        }
        """);
}

public static class MemoryWriteDefinition
{
    public static readonly ToolDefinition Value = new(
        "memory_write",
        "Save one short fact so that you can read it in a later chat.",
        """
        {
          "type": "object",
          "properties": {
            "fact": { "type": "string", "description": "The fact to save. One or two sentences." }
          },
          "required": ["fact"]
        }
        """);
}
