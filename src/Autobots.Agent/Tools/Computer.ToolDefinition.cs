namespace Autobots.Agent.Tools;

public static class ShellDefinition
{
    public static readonly ToolDefinition Value = new(
        "shell",
        "Run a shell command on your computer (Linux). Commands start in your home folder. Files there stay between chats. Output and errors come back as text. A command stops after at most 5 minutes, so start longer work, such as a long build, a test run, a server or a coding agent CLI, as its own statement nohup <command> < /dev/null > <log> 2>&1 &, never after &&, and read the log to follow it. A sign-in that prints a one-time code or a URL and then waits works the same way: read the log after a few seconds and give the person the code and the URL. A program with a window, such as autobots-browser <url>, opens on your screen; take a screenshot first if your screen is not running. If the computer has coding CLIs (claude, copilot, opencode), they have the skills and MCP servers of the bot.",
        """
        {
          "type": "object",
          "properties": {
            "command": { "type": "string", "description": "The command, run with sh -c." },
            "cwd": { "type": "string", "description": "Optional. The folder the command starts in. A relative path starts in your home folder." },
            "timeout_seconds": { "type": "integer", "description": "Optional. The command stops after this time. Default 120, most 300." }
          },
          "required": ["command"]
        }
        """);
}

public static class ReadFileDefinition
{
    public static readonly ToolDefinition Value = new(
        "read_file",
        "Read a text file on your computer. A relative path starts in your home folder. A long file comes in ranges of lines: use offset and limit to read the next range.",
        """
        {
          "type": "object",
          "properties": {
            "path": { "type": "string", "description": "The path of the file." },
            "offset": { "type": "integer", "description": "Optional. The first line to read, from 1. Default 1." },
            "limit": { "type": "integer", "description": "Optional. The most lines to read. Default 2000, most 2000." }
          },
          "required": ["path"]
        }
        """);
}

public static class WriteFileDefinition
{
    public static readonly ToolDefinition Value = new(
        "write_file",
        "Write a text file on your computer. It makes missing folders and replaces a file that exists. A relative path starts in your home folder.",
        """
        {
          "type": "object",
          "properties": {
            "path": { "type": "string", "description": "The path of the file." },
            "content": { "type": "string", "description": "The full text of the file." }
          },
          "required": ["path", "content"]
        }
        """);
}

public static class ListFilesDefinition
{
    public static readonly ToolDefinition Value = new(
        "list_files",
        "List the files and folders in one folder of your computer. A relative path starts in your home folder.",
        """
        {
          "type": "object",
          "properties": {
            "path": { "type": "string", "description": "Optional. The folder. Default is your home folder." }
          }
        }
        """);
}

public static class ScreenshotDefinition
{
    public static readonly ToolDefinition Value = new(
        "screenshot",
        "Take a screenshot of your computer screen. The image comes back with the result. The screen starts when it is not running.",
        """
        {
          "type": "object",
          "properties": {}
        }
        """);
}

public static class ClickDefinition
{
    public static readonly ToolDefinition Value = new(
        "click",
        "Click at a point on your computer screen. Take a screenshot first to find the point.",
        """
        {
          "type": "object",
          "properties": {
            "x": { "type": "integer", "description": "The x point of the click." },
            "y": { "type": "integer", "description": "The y point of the click." },
            "button": { "type": "string", "enum": ["left", "right"], "description": "Optional. The mouse button. Default is left." }
          },
          "required": ["x", "y"]
        }
        """);
}

public static class TypeDefinition
{
    public static readonly ToolDefinition Value = new(
        "type",
        "Type text into the focused window of your computer.",
        """
        {
          "type": "object",
          "properties": {
            "text": { "type": "string", "description": "The text to type." }
          },
          "required": ["text"]
        }
        """);
}

public static class ScrollDefinition
{
    public static readonly ToolDefinition Value = new(
        "scroll",
        "Scroll the screen of your computer.",
        """
        {
          "type": "object",
          "properties": {
            "direction": { "type": "string", "enum": ["up", "down", "left", "right"], "description": "The direction of the scroll." },
            "amount": { "type": "integer", "description": "Optional. The number of scroll steps, 1 to 20. Default is 5." }
          },
          "required": ["direction"]
        }
        """);
}
