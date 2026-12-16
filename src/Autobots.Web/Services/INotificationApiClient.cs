namespace Autobots.Web.Services;

/// <summary>What the account wants a push for in one space.</summary>
public sealed record NotificationSettingsInfo(bool Replies, bool Approvals, bool Routines);

/// <summary>The web reaches the push API only through this interface, so tests can use a fake.</summary>
public interface INotificationApiClient
{
    /// <summary>The public VAPID key, or null when the API cannot give it.</summary>
    Task<string?> GetPublicKeyAsync(CancellationToken cancellationToken);

    /// <summary>Saves the subscription of this browser. Returns an error message, or null.</summary>
    Task<string?> SubscribeAsync(string endpoint, string p256dh, string auth, CancellationToken cancellationToken);

    Task<string?> UnsubscribeAsync(string endpoint, CancellationToken cancellationToken);

    Task<NotificationSettingsInfo?> GetSettingsAsync(Guid spaceId, CancellationToken cancellationToken);

    Task<string?> SetSettingsAsync(Guid spaceId, NotificationSettingsInfo settings, CancellationToken cancellationToken);
}
