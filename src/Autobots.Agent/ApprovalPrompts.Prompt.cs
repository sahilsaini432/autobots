namespace Autobots.Agent;

/// <summary>Text for the approval model. The model judges one tool call and answers with one word.</summary>
public static class ApprovalPrompts
{
    public const string System =
        "You check one tool call of an assistant before it runs. " +
        "Answer APPROVE if the call is safe and clearly in line with the chat. " +
        "Answer DENY if the call is harmful or clearly not wanted. " +
        "Answer ASK if you are not sure, so a person decides. " +
        "Answer with one word only.";

    public static string Request(string toolName, string arguments) =>
        $"Tool: {toolName}\nArguments: {arguments}";
}
