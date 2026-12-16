using System.Net;

namespace Autobots.Web.Services;

/// <summary>Calls the computer API with the cookie session of the current browser request.</summary>
public sealed class ComputerApiClient(HttpClient http, IHttpContextAccessor accessor) : IComputerApiClient
{
    private sealed record SettingsDto(string? Provider, List<ComputerProviderInfo> Providers);

    public async Task<ComputerSettingsInfo?> GetSettingsAsync(Guid spaceId, CancellationToken cancellationToken) =>
        await ApiCalls.ReadAsync<SettingsDto>(http, accessor, $"/api/spaces/{spaceId}/computers/settings", cancellationToken) is { } settings
            ? new ComputerSettingsInfo(settings.Provider, settings.Providers)
            : null;

    public Task<ComputerResult> SetProviderAsync(Guid spaceId, string provider, CancellationToken cancellationToken) =>
        CallAsync(HttpMethod.Put, $"/api/spaces/{spaceId}/computers/settings", new { provider }, cancellationToken);

    public Task<ComputerResult> DeleteAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken) =>
        CallAsync(HttpMethod.Delete, $"/api/spaces/{spaceId}/bots/{botId}/computer", null, cancellationToken);

    private async Task<ComputerResult> CallAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        using var response = await ApiCalls.SendAsync(http, accessor, method, path, body, cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            return new ComputerResult(true, null);
        }

        return response.StatusCode == HttpStatusCode.Forbidden
            ? new ComputerResult(false, "Only an admin of the space can change computers.")
            : new ComputerResult(false, await ApiCalls.ReadErrorAsync(response, cancellationToken));
    }
}
