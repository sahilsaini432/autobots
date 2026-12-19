namespace Autobots.Web.Services;

/// <summary>Calls the memory and skill APIs with the cookie session of the current browser request.</summary>
public sealed class KnowledgeApiClient(HttpClient http, IHttpContextAccessor accessor) : IKnowledgeApiClient
{
    private sealed record FactDto(Guid Id, Guid? BotId, string Content, DateTimeOffset CreatedAt);

    private sealed record SkillDto(Guid Id, string Name, string Description, string Instructions, List<string> Files, List<Guid> BotIds);

    public async Task<IReadOnlyList<MemoryFactInfo>> ListFactsAsync(Guid spaceId, CancellationToken cancellationToken) =>
        (await ApiCalls.ReadAsync<List<FactDto>>(http, accessor, $"/api/spaces/{spaceId}/memory", cancellationToken))?
            .Select(f => new MemoryFactInfo(f.Id, f.BotId, f.Content, f.CreatedAt)).ToList() ?? [];

    public Task<string?> AddFactAsync(Guid spaceId, Guid? botId, string content, CancellationToken cancellationToken) =>
        ApiCalls.ChangeAsync(http, accessor, HttpMethod.Post, $"/api/spaces/{spaceId}/memory", new { content, botId }, cancellationToken);

    public Task<string?> DeleteFactAsync(Guid spaceId, Guid factId, CancellationToken cancellationToken) =>
        ApiCalls.ChangeAsync(http, accessor, HttpMethod.Delete, $"/api/spaces/{spaceId}/memory/{factId}", null, cancellationToken);

    public async Task<IReadOnlyList<SkillInfo>> ListSkillsAsync(Guid spaceId, CancellationToken cancellationToken) =>
        (await ApiCalls.ReadAsync<List<SkillDto>>(http, accessor, $"/api/spaces/{spaceId}/skills", cancellationToken))?
            .Select(s => new SkillInfo(s.Id, s.Name, s.Description, s.Instructions, s.Files, s.BotIds)).ToList() ?? [];

    public Task<string?> CreateSkillAsync(Guid spaceId, SkillInput input, CancellationToken cancellationToken) =>
        ApiCalls.ChangeAsync(http, accessor, HttpMethod.Post, $"/api/spaces/{spaceId}/skills", new
        {
            name = input.Name,
            description = input.Description,
            instructions = input.Instructions,
            files = input.Files.Select(f => new { path = f.Path, content = f.Content }),
        }, cancellationToken);

    public Task<string?> DeleteSkillAsync(Guid spaceId, Guid skillId, CancellationToken cancellationToken) =>
        ApiCalls.ChangeAsync(http, accessor, HttpMethod.Delete, $"/api/spaces/{spaceId}/skills/{skillId}", null, cancellationToken);

    public Task<string?> SetSkillAttachedAsync(Guid spaceId, Guid botId, Guid skillId, bool attached, CancellationToken cancellationToken) =>
        ApiCalls.ChangeAsync(http, accessor, attached ? HttpMethod.Put : HttpMethod.Delete, $"/api/spaces/{spaceId}/bots/{botId}/skills/{skillId}", null, cancellationToken);
}
