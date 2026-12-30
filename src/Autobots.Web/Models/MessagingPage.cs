using Autobots.Web.Services;

namespace Autobots.Web.Models;

public sealed record MessagingPage(
    Guid BotId,
    string BotName,
    IReadOnlyList<MessagingAppInfo> Apps,
    IReadOnlyList<MessagingConnectionInfo> Connections,
    string? Error = null,
    string? FailedProvider = null,
    IReadOnlyDictionary<string, string>? PreservedFields = null,
    IReadOnlyDictionary<string, MessagingNotificationsInfo>? Notifications = null);
