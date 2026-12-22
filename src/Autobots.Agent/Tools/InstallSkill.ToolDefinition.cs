namespace Autobots.Agent.Tools;

public static class InstallSkillDefinition
{
    public static readonly ToolDefinition Value = new(
        "install_skill",
        "Install a skill for this bot. Give exactly one source: library_name for a skill in the library of the space, github for an owner/repo, a github.com address, or the source from find_extensions, chat_file for a file the person attached in this chat, or computer_folder for a folder on the computer of the bot. The person sees the source and approves the install first. For a skill that you write, first write a folder with a SKILL.md file on the computer. The file has name and description in its header, then the steps. Install that folder with computer_folder.",
        """
        {
          "type": "object",
          "properties": {
            "library_name": { "type": "string", "description": "The name of a skill in the library of the space." },
            "github": { "type": "string", "description": "A GitHub source: owner/repo, a github.com address, or the source from find_extensions." },
            "chat_file": { "type": "string", "description": "The name of a file attached in this chat. A zip package or one SKILL.md file." },
            "computer_folder": { "type": "string", "description": "A folder on the computer of the bot with a SKILL.md file." }
          }
        }
        """);
}
