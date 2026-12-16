namespace Autobots.Web.Services;

public sealed record ProviderPreset(string Label, string BaseUrl, bool ApiKeyRequired);

/// <summary>The labels and defaults come from the server, so the web holds no list of providers.</summary>
public sealed record ProviderInfo(string Id, string Label, bool BaseUrlRequired, string? DefaultBaseUrl, IReadOnlyList<ProviderPreset> Presets);

public sealed record ModelConnectionInfo(Guid Id, string Name, string Kind, string? BaseUrl, string? DefaultModelId, bool HasApiKey);

public sealed record ConnectionInput(string Name, string Kind, string? BaseUrl, string? ApiKey, string? DefaultModelId);

public sealed record RoleInfo(string Role, Guid ConnectionId, string ConnectionName, string ModelId, string Source);

public sealed record SpaceRolesInfo(IReadOnlyList<RoleInfo> Overrides, IReadOnlyList<RoleInfo> Effective);

public sealed record ModelTestResult(bool Ok, string Message);

/// <summary>The outcome of a write. <see cref="Error"/> is the message to show when it failed.</summary>
public sealed record ModelWriteResult(bool Succeeded, string? Error);

public sealed record ModelOAuthSessionInfo(
    Guid LoginId,
    string Provider,
    string Mode,
    string VerificationUri,
    string? UserCode,
    DateTimeOffset ExpiresAt);

public sealed record ModelOAuthStatusInfo(string Status, ModelConnectionInfo? Connection, string? Error = null);

public sealed record ModelOAuthStartResult(bool Succeeded, ModelOAuthSessionInfo? Session, string? Error);

public sealed record ModelOAuthStatusResult(bool Succeeded, ModelOAuthStatusInfo? Status, string? Error);

public sealed record ModelOAuthCompleteResult(bool Succeeded, ModelOAuthStatusInfo? Status, string? Error);

/// <summary>The web reaches the model settings only through this interface, so tests can use a fake.</summary>
public interface IModelApiClient
{
    Task<IReadOnlyList<ProviderInfo>> ProvidersAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<ModelConnectionInfo>> ConnectionsAsync(CancellationToken cancellationToken);

    Task<ModelWriteResult> CreateConnectionAsync(ConnectionInput input, CancellationToken cancellationToken);

    Task<ModelOAuthStartResult> StartOAuthAsync(string provider, string name, string? defaultModelId, CancellationToken cancellationToken);

    Task<ModelOAuthStatusResult> OAuthStatusAsync(Guid loginId, CancellationToken cancellationToken);

    Task<ModelOAuthCompleteResult> CompleteOAuthAsync(Guid loginId, string code, CancellationToken cancellationToken);

    Task<ModelWriteResult> DeleteConnectionAsync(Guid id, CancellationToken cancellationToken);

    Task<ModelTestResult> TestConnectionAsync(Guid id, CancellationToken cancellationToken);

    Task<IReadOnlyList<RoleInfo>> AccountRolesAsync(CancellationToken cancellationToken);

    Task<SpaceRolesInfo> SpaceRolesAsync(Guid spaceId, CancellationToken cancellationToken);

    /// <summary>Sets a role. <paramref name="spaceId"/> is null for the account default.</summary>
    Task<ModelWriteResult> SetRoleAsync(Guid? spaceId, string role, Guid connectionId, string modelId, CancellationToken cancellationToken);

    Task<ModelWriteResult> ClearRoleAsync(Guid? spaceId, string role, CancellationToken cancellationToken);
}
