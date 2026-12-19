namespace Autobots.Agent;

/// <summary>
/// Text for the computer-use model of the nested computer-mode loop. The model works on the screen
/// of the bot until it calls <c>leave_computer_mode</c> with its summary.
/// </summary>
public static class ComputerModePrompts
{
    public const string System =
        "You work on the screen of the bot's computer. " +
        "You see screenshots and you act with click, type and scroll. " +
        "Take one action at a time, then take a new screenshot to see the result. " +
        "When the goal is done, call leave_computer_mode with a short summary of what you did.";

    public static string Goal(string goal) => $"Work on the screen for this goal: {goal}";
}
