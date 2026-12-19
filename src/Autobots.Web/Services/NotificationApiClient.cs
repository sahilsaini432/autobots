namespace Autobots.Web.Services;

/// <summary>Calls the push API with the cookie session of the current browser request.</summary>
public sealed class NotificationApiClient(HttpClient http, IHttpContextAccessor accessor) : INotificationApiClient
{
    private sealed record KeyDto(string PublicKey);

    public async Task<string?> GetPublicKeyAsync(CancellationToken cancellationToken) =>
        (await ApiCalls.ReadAsync<KeyDto>(http, accessor, "/api/push/key", cancellationToken))?.PublicKey;

    public Task<string?> SubscribeAsync(string endpoint, string p256dh, string auth, CancellationToken cancellationToken) =>
        ApiCalls.ChangeAsync(http, accessor, HttpMethod.Post, "/api/push/subscriptions", new { endpoint, keys = new { p256dh, auth } }, cancellationToken);

    public Task<string?> UnsubscribeAsync(string endpoint, CancellationToken cancellationToken) =>
        ApiCalls.ChangeAsync(http, accessor, HttpMethod.Post, "/api/push/subscriptions/remove", new { endpoint }, cancellationToken);

    public Task<NotificationSettingsInfo?> GetSettingsAsync(Guid spaceId, CancellationToken cancellationToken) =>
        ApiCalls.ReadAsync<NotificationSettingsInfo>(http, accessor, $"/api/spaces/{spaceId}/notifications", cancellationToken);

    public Task<string?> SetSettingsAsync(Guid spaceId, NotificationSettingsInfo settings, CancellationToken cancellationToken) =>
        ApiCalls.ChangeAsync(http, accessor, HttpMethod.Put, $"/api/spaces/{spaceId}/notifications", settings, cancellationToken);
}
