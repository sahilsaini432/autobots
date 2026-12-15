namespace Autobots.Agent.Tools;

public static class EnterComputerModeDefinition
{
    public static readonly ToolDefinition Value = new(
        "enter_computer_mode",
        "Work on your computer screen with a screen specialist. Give the goal of the screen work in a few words. You get a summary when the work is done.",
        """
        {
          "type": "object",
          "properties": {
            "goal": { "type": "string", "description": "The goal of the screen work, in a few words." }
          },
          "required": ["goal"]
        }
        """);
}

public static class LeaveComputerModeDefinition
{
    public static readonly ToolDefinition Value = new(
        "leave_computer_mode",
        "Finish the screen work and give the summary back.",
        """
        {
          "type": "object",
          "properties": {
            "summary": { "type": "string", "description": "What you did on the screen and what it shows now." }
          },
          "required": ["summary"]
        }
        """);
}
