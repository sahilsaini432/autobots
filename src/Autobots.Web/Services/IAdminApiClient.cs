namespace Autobots.Web.Services;

public sealed record AdminAccount(Guid Id, string? Email, string Name, bool IsAdmin, int Spaces, DateTimeOffset CreatedAt);

public sealed record AdminSpace(Guid Id, string Name, string? Owner, int Members, int Bots, DateTimeOffset CreatedAt);

public sealed record AdminRun(Guid Id, string Status, string Trigger, string? Bot, string? Space, string? Account, string? LeaseOwner, DateTimeOffset? LeaseExpiresAt, string? Error, DateTimeOffset CreatedAt);

public sealed record AdminComputer(Guid Id, string Kind, string Scope, string State, string? Space, string? Bot, DateTimeOffset? LastUsedAt, DateTimeOffset CreatedAt);

public sealed record AdminExperiment(string Key, IReadOnlyList<string> Variants, bool Enabled);

/// <summary>The web reaches the admin API only through this interface, so tests can use a fake.</summary>
public interface IAdminApiClient
{
    Task<IReadOnlyList<AdminAccount>> ListAccountsAsync(string? search, CancellationToken cancellationToken);

    Task<string?> SetAdminAsync(Guid accountId, bool isAdmin, CancellationToken cancellationToken);

    Task<IReadOnlyList<AdminSpace>> ListSpacesAsync(string? search, CancellationToken cancellationToken);

    Task<IReadOnlyList<AdminRun>> ListRunsAsync(string? status, CancellationToken cancellationToken);

    Task<IReadOnlyList<AdminComputer>> ListComputersAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<AdminExperiment>> ListExperimentsAsync(CancellationToken cancellationToken);

    Task<string?> SetExperimentAsync(string key, bool enabled, CancellationToken cancellationToken);
}
