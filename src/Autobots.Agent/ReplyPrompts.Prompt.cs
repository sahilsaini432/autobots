namespace Autobots.Agent;

/// <summary>Text that the model reads. It is not shown to the user.</summary>
public static class ReplyPrompts
{
    /// <summary>
    /// Added after a partial reply when another process takes over a run.
    /// The model continues the reply and does not start it again.
    /// </summary>
    public const string ContinueReply =
        "Your previous reply was cut off. Continue it from the exact place where it stopped. Do not repeat any text.";
}
