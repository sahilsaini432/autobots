namespace Autobots.Web.Services;

public sealed record RoutineInfo(Guid Id, Guid BotId, string Name, string Prompt, string Cron, bool Paused, Guid? ThreadId, DateTimeOffset? NextRunAt);

public sealed record RoutineInput(Guid BotId, string Name, string Prompt, string Cron);

/// <summary>The outcome of a routine call. <see cref="Missing"/> is true when the routine or the access is gone.</summary>
public sealed record RoutineResult(bool Succeeded, string? Error, bool Missing = false);

/// <summary>The web reaches the routine API only through this interface, so tests can use a fake.</summary>
public interface IRoutineApiClient
{
    /// <summary>Returns the routines of the account in a space. Returns an empty list when the API cannot answer.</summary>
    Task<IReadOnlyList<RoutineInfo>> ListAsync(Guid spaceId, CancellationToken cancellationToken);

    Task<RoutineResult> CreateAsync(Guid spaceId, RoutineInput input, CancellationToken cancellationToken);

    Task<RoutineResult> PauseAsync(Guid spaceId, Guid routineId, CancellationToken cancellationToken);

    Task<RoutineResult> ResumeAsync(Guid spaceId, Guid routineId, CancellationToken cancellationToken);

    Task<RoutineResult> DeleteAsync(Guid spaceId, Guid routineId, CancellationToken cancellationToken);
}
