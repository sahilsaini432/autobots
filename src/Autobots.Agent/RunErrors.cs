namespace Autobots.Agent;

/// <summary>A failure that a new attempt cannot fix, for example a role with no model. The run ends as failed.</summary>
public sealed class PermanentRunException(string message) : Exception(message);

/// <summary>The user stopped the run, or the run no longer exists.</summary>
public sealed class RunStoppedException() : Exception("The run was stopped.");
