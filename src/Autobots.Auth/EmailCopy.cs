using Microsoft.Extensions.Logging;

namespace Autobots.Auth;

/// <summary>
/// The lifecycle emails whose wording a deployment supplies. This repository holds keys and
/// <c>{placeholders}</c> only. Keep it in step with <c>packages/auth/src/email-copy/email-keys.ts</c>.
/// </summary>
public static class EmailCopyKeys
{
    public const string Welcome = "welcome";

    public static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string[]>> All =
        new Dictionary<string, IReadOnlyDictionary<string, string[]>>
        {
            [Welcome] = new Dictionary<string, string[]>
            {
                ["subject"] = [],
                ["intro"] = [],
                ["communityTitle"] = [],
                ["community"] = ["discord"],
                ["starTitle"] = [],
                ["star"] = ["star"],
                ["starLink"] = [],
                ["closing"] = [],
                ["signature"] = [],
            },
        };
}

/// <summary>Sends a lifecycle email by copy id. The deployment decides the wording and the transport.</summary>
public interface IEmailSender
{
    Task SendAsync(string toAddress, string copyId, CancellationToken cancellationToken = default);
}

/// <summary>The development sender. It writes the copy id to the log and sends nothing.</summary>
internal sealed partial class LogEmailSender(ILogger<LogEmailSender> logger) : IEmailSender
{
    public Task SendAsync(string toAddress, string copyId, CancellationToken cancellationToken = default)
    {
        LogEmail(logger, copyId, toAddress);
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Email {CopyId} to {To} (development: log only)")]
    private static partial void LogEmail(ILogger logger, string copyId, string to);
}
