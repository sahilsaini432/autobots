using Autobots.Web.Services;

namespace Autobots.Web.Tests;

/// <summary>A fake group API for the web tests. It keeps groups in memory and records the calls.</summary>
internal sealed class FakeGroupApiClient : IGroupApiClient
{
    public List<GroupInfo> Groups { get; } = [];

    public List<string> Calls { get; } = [];

    public string? CreateError { get; set; }

    public string? UpdateError { get; set; }

    public Task<IReadOnlyList<GroupInfo>> ListAsync(Guid spaceId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<GroupInfo>>(Groups.ToList());

    public Task<GroupResult> GetAsync(Guid spaceId, Guid groupId, CancellationToken cancellationToken) =>
        Task.FromResult(Groups.FirstOrDefault(g => g.Id == groupId) is { } group ? new GroupResult(true, null, group) : Missing());

    public Task<GroupResult> CreateAsync(Guid spaceId, GroupInput input, CancellationToken cancellationToken)
    {
        Calls.Add($"create {spaceId} {input.Name}");
        if (CreateError is not null)
        {
            return Task.FromResult(new GroupResult(false, CreateError));
        }

        var group = new GroupInfo(Guid.NewGuid(), input.Name, input.LeadBotId, input.BotIds.ToList());
        Groups.Add(group);
        return Task.FromResult(new GroupResult(true, null, group));
    }

    public Task<GroupResult> UpdateAsync(Guid spaceId, Guid groupId, GroupInput input, CancellationToken cancellationToken)
    {
        Calls.Add($"update {groupId} {input.Name}");
        var index = Groups.FindIndex(g => g.Id == groupId);
        if (index < 0)
        {
            return Task.FromResult(Missing());
        }

        if (UpdateError is not null)
        {
            return Task.FromResult(new GroupResult(false, UpdateError));
        }

        Groups[index] = new GroupInfo(groupId, input.Name, input.LeadBotId, input.BotIds.ToList());
        return Task.FromResult(new GroupResult(true, null, Groups[index]));
    }

    public Task<GroupResult> DeleteAsync(Guid spaceId, Guid groupId, CancellationToken cancellationToken)
    {
        Calls.Add($"delete {groupId}");
        return Task.FromResult(Groups.RemoveAll(g => g.Id == groupId) > 0 ? new GroupResult(true, null) : Missing());
    }

    private static GroupResult Missing() => new(false, "This group is not available.", Missing: true);
}
