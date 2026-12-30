namespace Autobots.Web.Services;

/// <summary>One value that a messaging app needs. The name, label and secret flag come from the server.</summary>
public sealed record MessagingFieldInfo(string Name, string Label, bool Secret, bool Optional = false);

/// <summary>The labels come from the server, so the web holds no list of messaging apps.</summary>
public sealed record MessagingAppInfo(string Id, string Label, string Help, IReadOnlyList<MessagingFieldInfo> Fields, string? WebhookPath = null, string? WebhookHelp = null);

public sealed record MessagingDestinationInfo(Guid ThreadId, string Name);

public sealed record MessagingNotificationsInfo(Guid? SelectedThreadId, IReadOnlyList<MessagingDestinationInfo> Conversations);

/// <summary>A bot that is connected to an app. The credential never comes back from the API.</summary>
public sealed record MessagingConnectionInfo(string Provider, string Label, string ExternalName);

public sealed record MessagingResult(bool Succeeded, string? Error);

/// <summary>The web reaches the messaging settings of a bot only through this interface, so tests can use a fake.</summary>
public interface IMessagingApiClient
{
    Task<IReadOnlyList<MessagingAppInfo>> AppsAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<MessagingConnectionInfo>> ConnectionsAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken);

    Task<MessagingResult> ConnectAsync(Guid spaceId, Guid botId, string provider, IReadOnlyDictionary<string, string> fields, CancellationToken cancellationToken);

    Task<MessagingResult> DisconnectAsync(Guid spaceId, Guid botId, string provider, CancellationToken cancellationToken);

    Task<MessagingNotificationsInfo> NotificationsAsync(Guid spaceId, Guid botId, string provider, CancellationToken cancellationToken);

    Task<MessagingResult> SetNotificationsAsync(Guid spaceId, Guid botId, string provider, Guid? threadId, CancellationToken cancellationToken);
}
