namespace Autobots.Web.Services;

/// <summary>The web reaches the device sign-in of the CLI only through this interface, so tests can use a fake.</summary>
public interface IDeviceApiClient
{
    /// <summary>Allows or denies the CLI that shows <paramref name="userCode"/>. Returns an error message, or null.</summary>
    Task<string?> DecideAsync(string userCode, bool allow, CancellationToken cancellationToken);
}

/// <summary>Calls the device sign-in API with the cookie session of the current browser request.</summary>
public sealed class DeviceApiClient(HttpClient http, IHttpContextAccessor accessor) : IDeviceApiClient
{
    public Task<string?> DecideAsync(string userCode, bool allow, CancellationToken cancellationToken) =>
        ApiCalls.ChangeAsync(http, accessor, HttpMethod.Post, "/api/auth/device/decide", new { userCode, allow }, cancellationToken);
}
