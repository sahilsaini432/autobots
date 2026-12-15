namespace Autobots.Agent.Tools;

public static class WebSearchDefinition
{
    public static readonly ToolDefinition Value = new(
        "web_search",
        "Search the web and return the title, address and a short text of the best results.",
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
