namespace Autobots.Agent.Computers;

/// <summary>
/// The providers of the process. A computer row keeps the id of its provider in <c>kind</c>, so each call goes to the
/// provider that made the computer. A new computer uses the provider of its space, or <see cref="Provider"/>.
/// </summary>
public sealed class SandboxHost
{
    private readonly List<ISandboxProvider> _providers;

    /// <summary>One provider, or none when computers are off.</summary>
    public SandboxHost(ISandboxProvider? provider)
        : this(provider is null ? [] : [provider], null)
    {
    }

    /// <param name="defaultId">The provider of a space that chose none. Null means the first provider.</param>
    public SandboxHost(IEnumerable<ISandboxProvider> providers, string? defaultId)
    {
        _providers = [.. providers];
        Provider = _providers.FirstOrDefault(p => p.Id == defaultId) ?? _providers.FirstOrDefault();
    }

    /// <summary>The default provider, or null when computers are off.</summary>
    public ISandboxProvider? Provider { get; }

    public IReadOnlyList<ISandboxProvider> Providers => _providers;

    /// <summary>True when a provider of the process offers screens.</summary>
    public bool HasScreens => _providers.Any(p => p is IScreenProvider);

    public ISandboxProvider? Find(string? id) => _providers.FirstOrDefault(p => p.Id == id);
}
