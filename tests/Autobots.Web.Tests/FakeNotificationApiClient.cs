using Autobots.Web.Services;

namespace Autobots.Web.Tests;

/// <summary>Keeps the notification settings in memory.</summary>
internal sealed class FakeNotificationApiClient : INotificationApiClient
{
    public NotificationSettingsInfo Settings { get; private set; } = new(true, true, true);

    public Task<string?> GetPublicKeyAsync(CancellationToken cancellationToken) => Task.FromResult<string?>("public-key");

    public Task<string?> SubscribeAsync(string endpoint, string p256dh, string auth, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

    public Task<string?> UnsubscribeAsync(string endpoint, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

    public Task<NotificationSettingsInfo?> GetSettingsAsync(Guid spaceId, CancellationToken cancellationToken) => Task.FromResult<NotificationSettingsInfo?>(Settings);

    public Task<string?> SetSettingsAsync(Guid spaceId, NotificationSettingsInfo settings, CancellationToken cancellationToken)
    {
        Settings = settings;
        return Task.FromResult<string?>(null);
    }
}
