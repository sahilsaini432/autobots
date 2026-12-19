using Autobots.Agent.Tools;

namespace Autobots.Agent.Pages;

public static class PageCreateDefinition
{
    public static readonly ToolDefinition Value = new(
        "page_create",
        """
        Make a page for something that reads better as a page than as a message: a report, a list, a dashboard. The chat shows it as a card that opens full screen.
        Write the content in Markdown. For a chart, use a fenced block with the language chart and JSON: {"type":"bar"|"line"|"pie","title":"...","labels":["..."],"series":[{"name":"...","values":[1,2]}]}. For a diagram, use a fenced mermaid block. For a picture, add it with page_picture and write ![description](picture:name).
        To change a page later, use page_update with its id; do not make a new page.
        """,
        """
        {
          "type": "object",
          "properties": {
            "title": { "type": "string", "description": "A short title." },
            "content": { "type": "string", "description": "The page in Markdown." }
          },
          "required": ["title", "content"]
        }
        """);
}

public static class PageUpdateDefinition
{
    public static readonly ToolDefinition Value = new(
        "page_update",
        "Replace the content of a page of this chat with a new version. The link and the pictures stay. Read the page first if you do not have its content.",
        """
        {
          "type": "object",
          "properties": {
            "page_id": { "type": "string", "description": "The id from page_create." },
            "content": { "type": "string", "description": "The whole new page in Markdown." },
            "title": { "type": "string", "description": "Optional. A new title." }
          },
          "required": ["page_id", "content"]
        }
        """);
}

public static class PageReadDefinition
{
    public static readonly ToolDefinition Value = new(
        "page_read",
        "Read the current Markdown, version and picture names of a page of this chat.",
        """
        {
          "type": "object",
          "properties": {
            "page_id": { "type": "string", "description": "The id from page_create." }
          },
          "required": ["page_id"]
        }
        """);
}

public static class PagePictureDefinition
{
    public static readonly ToolDefinition Value = new(
        "page_picture",
        "Add a picture to a page from a public web address or from a file on your computer. The picture is stored as a still image of at most 1600 px. A page holds at most 24 pictures; the same name replaces a picture.",
        """
        {
          "type": "object",
          "properties": {
            "page_id": { "type": "string", "description": "The id from page_create." },
            "name": { "type": "string", "description": "A short name with lowercase letters, digits and dashes, for example sales-chart." },
            "url": { "type": "string", "description": "The address of the image. Give url or path." },
            "path": { "type": "string", "description": "The path of the image file on your computer. Give url or path." }
          },
          "required": ["page_id", "name"]
        }
        """);
}
