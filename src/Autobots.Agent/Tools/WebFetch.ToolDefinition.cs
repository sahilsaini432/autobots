namespace Autobots.Agent.Tools;

public static class WebFetchDefinition
{
    public static readonly ToolDefinition Value = new(
        "web_fetch",
        "Fetch a public web page and return its text. Use it to read a page when you know its address.",
        """
        {
          "type": "object",
          "properties": {
            "url": { "type": "string", "description": "The full address of the page. It starts with http:// or https://." }
          },
          "required": ["url"]
        }
        """);
}
