using Autobots.Agent.Tools;
using Autobots.Data.Entities;

namespace Autobots.Agent;

/// <summary>Text that the model reads. It is not shown to the user.</summary>
public static class MemoryPrompts
{
    /// <summary>
    /// The saved facts of the bot and its space, newest first. The run adds it after the instructions. It changes only
    /// when a fact changes, so it does not break the cached prefix between runs.
    /// </summary>
    public static string Recall(IEnumerable<MemoryEntry> facts) =>
        "Facts that you saved in earlier chats. Use them when they help. They can be old; the person can correct them.\n"
        + MemoryFacts.ListOf(facts);
}
