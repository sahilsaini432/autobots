namespace Autobots.Cli;

/// <summary>A failure that the CLI shows as one line and exit code 1, without a stack trace.</summary>
public sealed class CliException(string message) : Exception(message);
