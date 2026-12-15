using Autobots.Web.Services;

namespace Autobots.Web.Tests;

/// <summary>A fake routine API for the web tests. It keeps routines in memory and records the calls.</summary>
internal sealed class FakeRoutineApiClient : IRoutineApiClient
{
    public List<RoutineInfo> Routines { get; } = [];

    public List<string> Calls { get; } = [];

    public string? CreateError { get; set; }

    public Task<IReadOnlyList<RoutineInfo>> ListAsync(Guid spaceId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<RoutineInfo>>(Routines.ToList());

    public Task<RoutineResult> CreateAsync(Guid spaceId, RoutineInput input, CancellationToken cancellationToken)
    {
        Calls.Add($"create {input.BotId} {input.Name} {input.Cron}");
        if (CreateError is not null)
        {
            return Task.FromResult(new RoutineResult(false, CreateError));
        }

        Routines.Add(new RoutineInfo(Guid.NewGuid(), input.BotId, input.Name, input.Prompt, input.Cron, false, null, null));
        return Task.FromResult(new RoutineResult(true, null));
    }

    public Task<RoutineResult> PauseAsync(Guid spaceId, Guid routineId, CancellationToken cancellationToken) => ChangeAsync("pause", routineId, r => r with { Paused = true });

    public Task<RoutineResult> ResumeAsync(Guid spaceId, Guid routineId, CancellationToken cancellationToken) => ChangeAsync("resume", routineId, r => r with { Paused = false });

    public Task<RoutineResult> DeleteAsync(Guid spaceId, Guid routineId, CancellationToken cancellationToken)
    {
        Calls.Add($"delete {routineId}");
        return Task.FromResult(Routines.RemoveAll(r => r.Id == routineId) > 0 ? new RoutineResult(true, null) : Missing());
    }

    private Task<RoutineResult> ChangeAsync(string call, Guid routineId, Func<RoutineInfo, RoutineInfo> change)
    {
        Calls.Add($"{call} {routineId}");
        var index = Routines.FindIndex(r => r.Id == routineId);
        if (index < 0)
        {
            return Task.FromResult(Missing());
        }

        Routines[index] = change(Routines[index]);
        return Task.FromResult(new RoutineResult(true, null));
    }

    private static RoutineResult Missing() => new(false, "This routine is not available.", Missing: true);
}
