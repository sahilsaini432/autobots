using System.Net.Http.Headers;
using Autobots.Serialization;
using Newtonsoft.Json;

namespace Autobots.Web.Services;

/// <summary>Calls the memory and skill APIs with the cookie session of the current browser request.</summary>
public sealed class KnowledgeApiClient(HttpClient http, IHttpContextAccessor accessor) : IKnowledgeApiClient
{
    private sealed record FactDto(Guid Id, Guid? BotId, string Content, DateTimeOffset CreatedAt);

    private sealed record SkillDto(Guid Id, string Name, string Description, string Instructions, List<string> Files, List<Guid> BotIds);

    private sealed record InstallDto(List<string> Added, List<string> Skipped);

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
        }, cancellationToken);

    public Task<string?> DeleteSkillAsync(Guid spaceId, Guid skillId, CancellationToken cancellationToken) =>
        ApiCalls.ChangeAsync(http, accessor, HttpMethod.Delete, $"/api/spaces/{spaceId}/skills/{skillId}", null, cancellationToken);

    public Task<string?> SetSkillAttachedAsync(Guid spaceId, Guid botId, Guid skillId, bool attached, CancellationToken cancellationToken) =>
        ApiCalls.ChangeAsync(http, accessor, attached ? HttpMethod.Put : HttpMethod.Delete, $"/api/spaces/{spaceId}/bots/{botId}/skills/{skillId}", null, cancellationToken);

    public async Task<SkillInstallOutcome> InstallSkillsAsync(Guid spaceId, Guid? botId, Stream zip, CancellationToken cancellationToken)
    {
        using var form = new MultipartFormDataContent();
        var file = new StreamContent(zip);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        form.Add(file, "file", "skill.zip");
        var path = $"/api/spaces/{spaceId}/skills/package";
        return await InstallOutcomeAsync(HttpMethod.Post, botId is { } bot ? $"{path}?botId={bot}" : path, form, cancellationToken);
    }

    public Task<SkillInstallOutcome> InstallSkillsFromGitHubAsync(Guid spaceId, Guid? botId, string source, CancellationToken cancellationToken) =>
        InstallOutcomeAsync(HttpMethod.Post, $"/api/spaces/{spaceId}/skills/github", new { source, botId }, cancellationToken);

    private async Task<SkillInstallOutcome> InstallOutcomeAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await ApiCalls.SendAsync(http, accessor, method, path, body, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return new SkillInstallOutcome(await ApiCalls.ReadErrorAsync(response, cancellationToken), [], []);
            }

            var installed = await response.Content.ReadJsonAsync<InstallDto>(cancellationToken);
            return installed is null
                ? new SkillInstallOutcome("Something went wrong. Try again.", [], [])
                : new SkillInstallOutcome(null, installed.Added, installed.Skipped);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException)
        {
            return new SkillInstallOutcome("Something went wrong. Try again.", [], []);
        }
    }
}
