namespace Autobots.Agent.Computers;

/// <summary>What a provider needs to make one computer.</summary>
/// <param name="Name">A stable name. The provider finds the same computer again by this name.</param>
/// <param name="Scope"><c>team</c> (shared by the bots of a space) or <c>private</c> (one bot).</param>
/// <param name="Image">The image that the person chose for the bot, or null for the default image of the provider.</param>
public sealed record SandboxSpec(Guid ComputerId, Guid SpaceId, Guid? BotId, string Name, string Scope, string? Image = null);

/// <summary>The result of a command. <see cref="Output"/> holds stdout and stderr together.</summary>
public sealed record ExecResult(int ExitCode, string Output, string Error);

/// <summary>
/// Runs commands in a computer. A provider only makes, starts, stops and deletes the computer and runs commands in it.
/// Files and the file tools use commands (see <see cref="SandboxFiles"/>), so every provider gets them for free.
/// </summary>
public interface ISandboxProvider
{
    /// <summary>The provider id. It is stored in the label <c>autobots.provider</c>.</summary>
    string Id { get; }

    /// <summary>The references of the images that a new computer can use. The first is the default. Empty when the provider offers no choice.</summary>
    IReadOnlyList<string> Images { get; }

    /// <summary>Makes the computer if it does not exist, starts it if it is stopped, and returns its handle. Safe to call again.</summary>
    Task<string> EnsureRunningAsync(SandboxSpec spec, CancellationToken cancellationToken);

    /// <summary>Runs one program with its arguments. The program gets no input, so a provider needs no stream to it.</summary>
    Task<ExecResult> ExecAsync(string handle, IReadOnlyList<string> command, IReadOnlyDictionary<string, string>? environment, CancellationToken cancellationToken);

    /// <summary>Stops the computer. The workspace stays. Stopping a stopped or missing computer is not an error.</summary>
    Task StopAsync(string handle, CancellationToken cancellationToken);

    /// <summary>Deletes the computer. The workspace volume stays, so a new computer of the same name gets it back.</summary>
    Task DeleteAsync(string handle, CancellationToken cancellationToken);
}
