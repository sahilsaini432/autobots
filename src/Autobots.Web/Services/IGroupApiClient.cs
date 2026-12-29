namespace Autobots.Web.Services;

/// <param name="LeadBotId">The bot that answers a message that tags no bot, or null.</param>
public sealed record GroupInfo(Guid Id, string Name, Guid? LeadBotId, IReadOnlyList<Guid> BotIds);

/// <param name="LeadBotId">The bot that answers a message that tags no bot, or null.</param>
public sealed record GroupInput(string Name, Guid? LeadBotId, IReadOnlyList<Guid> BotIds);

/// <summary>The outcome of a group call. <see cref="Missing"/> is true when the group or the access is gone.</summary>
public sealed record GroupResult(bool Succeeded, string? Error, GroupInfo? Group = null, bool Missing = false);

/// <summary>The web reaches the group API only through this interface, so tests can use a fake.</summary>
public interface IGroupApiClient
{
    /// <summary>Returns the groups of a space. Returns an empty list when the API cannot answer.</summary>
    Task<IReadOnlyList<GroupInfo>> ListAsync(Guid spaceId, CancellationToken cancellationToken);

    Task<GroupResult> GetAsync(Guid spaceId, Guid groupId, CancellationToken cancellationToken);

    Task<GroupResult> CreateAsync(Guid spaceId, GroupInput input, CancellationToken cancellationToken);

    Task<GroupResult> UpdateAsync(Guid spaceId, Guid groupId, GroupInput input, CancellationToken cancellationToken);

    Task<GroupResult> DeleteAsync(Guid spaceId, Guid groupId, CancellationToken cancellationToken);
}
