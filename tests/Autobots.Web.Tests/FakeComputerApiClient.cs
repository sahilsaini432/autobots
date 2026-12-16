using Autobots.Web.Services;

namespace Autobots.Web.Tests;

/// <summary>The computer API in memory. By default the server has no computers.</summary>
public sealed class FakeComputerApiClient : IComputerApiClient
{
    public ComputerSettingsInfo? Settings { get; set; }

    public List<string> ProvidersSet { get; } = [];

    public List<Guid> Deleted { get; } = [];

    public Task<ComputerSettingsInfo?> GetSettingsAsync(Guid spaceId, CancellationToken cancellationToken) => Task.FromResult(Settings);

    public Task<ComputerResult> SetProviderAsync(Guid spaceId, string provider, CancellationToken cancellationToken)
    {
        ProvidersSet.Add(provider);
        return Task.FromResult(new ComputerResult(true, null));
    }

    public Task<ComputerResult> DeleteAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken)
    {
        Deleted.Add(botId);
        return Task.FromResult(new ComputerResult(true, null));
    }
}
