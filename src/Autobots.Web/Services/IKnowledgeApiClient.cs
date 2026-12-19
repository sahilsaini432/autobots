namespace Autobots.Web.Services;

/// <param name="BotId">Null for a shared fact of the space.</param>
public sealed record MemoryFactInfo(Guid Id, Guid? BotId, string Content, DateTimeOffset CreatedAt);

public sealed record SkillFileInput(string Path, string Content);

public sealed record SkillInput(string Name, string Description, string Instructions, IReadOnlyList<SkillFileInput> Files);

public sealed record SkillInfo(Guid Id, string Name, string Description, string Instructions, IReadOnlyList<string> Files, IReadOnlyList<Guid> BotIds);

/// <summary>The web reaches the memory and skill APIs only through this interface, so tests can use a fake.</summary>
public interface IKnowledgeApiClient
{
    /// <summary>The facts of the space and its bots, newest first. Empty when the API cannot answer.</summary>
    Task<IReadOnlyList<MemoryFactInfo>> ListFactsAsync(Guid spaceId, CancellationToken cancellationToken);

    /// <summary>Saves a fact. A null bot saves it for every bot of the space. Returns null, or the error text.</summary>
    Task<string?> AddFactAsync(Guid spaceId, Guid? botId, string content, CancellationToken cancellationToken);

    Task<string?> DeleteFactAsync(Guid spaceId, Guid factId, CancellationToken cancellationToken);

    Task<IReadOnlyList<SkillInfo>> ListSkillsAsync(Guid spaceId, CancellationToken cancellationToken);

    Task<string?> CreateSkillAsync(Guid spaceId, SkillInput input, CancellationToken cancellationToken);

    Task<string?> DeleteSkillAsync(Guid spaceId, Guid skillId, CancellationToken cancellationToken);

    Task<string?> SetSkillAttachedAsync(Guid spaceId, Guid botId, Guid skillId, bool attached, CancellationToken cancellationToken);
}
