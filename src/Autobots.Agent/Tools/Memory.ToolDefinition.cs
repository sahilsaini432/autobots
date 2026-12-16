namespace Autobots.Agent.Tools;

public static class MemorySearchDefinition
{
    public static readonly ToolDefinition Value = new(
        "memory_search",
        "Search the facts that you saved before, best match first. Your newest facts are already in your instructions; search for older ones.",
        """
        {
          "type": "object",
          "properties": {
            "query": { "type": "string", "description": "The words to search for." }
          },
          "required": ["query"]
        }
        """);
}

public static class MemoryWriteDefinition
{
    public static readonly ToolDefinition Value = new(
        "memory_write",
        "Save one short fact so that you can use it in a later chat, for example what the person likes or how they want work done. Save a changed fact again and forget the old one.",
        """
        {
          "type": "object",
          "properties": {
            "fact": { "type": "string", "description": "The fact to save. One or two sentences." },
            "scope": { "type": "string", "enum": ["bot", "space"], "description": "bot (default): only you see it. space: every bot of the space sees it." }
          },
          "required": ["fact"]
        }
        """);
}

public static class MemoryForgetDefinition
{
    public static readonly ToolDefinition Value = new(
        "memory_forget",
        "Delete a saved fact that is no longer true or that the person asks you to forget.",
        """
        {
          "type": "object",
          "properties": {
            "fact": { "type": "string", "description": "The exact text of the saved fact." }
          },
          "required": ["fact"]
        }
        """);
}
