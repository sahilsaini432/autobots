namespace Autobots.Agent.Tools;

public static class ShellDefinition
{
    public static readonly ToolDefinition Value = new(
        "shell",
        "Run a shell command on your computer (Linux). Commands start in your home folder. Files there stay between chats. Output and errors come back as text.",
        """
        {
          "type": "object",
          "properties": {
            "command": { "type": "string", "description": "The command, run with sh -c." },
            "timeout_seconds": { "type": "integer", "description": "Optional. The command stops after this time. Default 30, most 55." }
          },
          "required": ["command"]
        }
        """);
}

public static class ReadFileDefinition
{
    public static readonly ToolDefinition Value = new(
        "read_file",
        "Read a text file on your computer. A relative path starts in your home folder.",
        """
        {
          "type": "object",
          "properties": {
            "path": { "type": "string", "description": "The path of the file." }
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
