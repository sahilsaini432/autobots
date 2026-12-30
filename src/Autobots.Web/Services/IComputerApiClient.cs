namespace Autobots.Web.Services;

public sealed record ComputerProviderInfo(string Id, string Name);

/// <param name="Reference">The value that a new bot sends to choose the image.</param>
/// <param name="Name">The name of the image, which the API takes from the reference.</param>
public sealed record ComputerImageInfo(string Reference, string Name);

/// <summary>The computer setting of a space. <see cref="Provider"/> is null when the server has no computers.</summary>
/// <param name="Images">The images that a new bot can choose. The first is the default.</param>
public sealed record ComputerSettingsInfo(string? Provider, IReadOnlyList<ComputerProviderInfo> Providers, IReadOnlyList<ComputerImageInfo>? Images = null);

public sealed record ComputerResult(bool Succeeded, string? Error);

/// <summary>The web reaches the computer API only through this interface, so tests can use a fake.</summary>
public interface IComputerApiClient
{
    /// <summary>Returns the computer setting of a space, or null when the API cannot answer.</summary>
    Task<ComputerSettingsInfo?> GetSettingsAsync(Guid spaceId, CancellationToken cancellationToken);

    Task<ComputerResult> SetProviderAsync(Guid spaceId, string provider, CancellationToken cancellationToken);

    /// <summary>Deletes the computer of a bot. The files in its home folder stay.</summary>
    Task<ComputerResult> DeleteAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken);

    /// <summary>Returns true when the computer of a bot runs. Null when the bot has no computer or the API cannot answer.</summary>
    Task<bool?> IsRunningAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken);

    Task<ComputerResult> StartAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken);

    Task<ComputerResult> StopAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken);
}
