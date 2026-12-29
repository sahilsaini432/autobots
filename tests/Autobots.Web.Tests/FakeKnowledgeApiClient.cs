using Autobots.Web.Services;

namespace Autobots.Web.Tests;

/// <summary>A fake knowledge API for the web tests. It keeps skills in memory and records the calls.</summary>
internal sealed class FakeKnowledgeApiClient : IKnowledgeApiClient
{
    public List<SkillInfo> Skills { get; } = [];

    public List<string> Calls { get; } = [];

    /// <summary>The zips that the install calls sent, with the space and the bot, so a test can open them.</summary>
    public List<(Guid SpaceId, Guid? BotId, byte[] Zip)> Installed { get; } = [];

    public List<(Guid SpaceId, Guid? BotId, string Source)> GitHubInstalls { get; } = [];

    /// <summary>The error text that the next install returns, or null when the install succeeds.</summary>
    public string? InstallError { get; set; }

    public string? AttachError { get; set; }

    /// <summary>The skipped texts that the next install returns.</summary>
    public List<string> InstallSkipped { get; set; } = [];

    public Task<IReadOnlyList<MemoryFactInfo>> ListFactsAsync(Guid spaceId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<MemoryFactInfo>>([]);

    public Task<string?> AddFactAsync(Guid spaceId, Guid? botId, string content, CancellationToken cancellationToken)
    {
        Calls.Add($"add-fact {content}");
        return Task.FromResult<string?>(null);
    }

    public Task<string?> DeleteFactAsync(Guid spaceId, Guid factId, CancellationToken cancellationToken)
    {
        Calls.Add($"delete-fact {factId}");
        return Task.FromResult<string?>(null);
    }

    public Task<IReadOnlyList<SkillInfo>> ListSkillsAsync(Guid spaceId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SkillInfo>>(Skills.ToList());

    public Task<string?> CreateSkillAsync(Guid spaceId, SkillInput input, CancellationToken cancellationToken)
    {
        Calls.Add($"create-skill {input.Name}");
        Skills.Add(new SkillInfo(Guid.NewGuid(), input.Name, input.Description, input.Instructions, [], []));
        return Task.FromResult<string?>(null);
    }

    public Task<string?> DeleteSkillAsync(Guid spaceId, Guid skillId, CancellationToken cancellationToken)
    {
        Calls.Add($"delete-skill {skillId}");
        Skills.RemoveAll(s => s.Id == skillId);
        return Task.FromResult<string?>(null);
    }

    public Task<string?> SetSkillAttachedAsync(Guid spaceId, Guid botId, Guid skillId, bool attached, CancellationToken cancellationToken)
    {
        Calls.Add($"{(attached ? "attach" : "detach")} {skillId}");
        if (AttachError is not null)
        {
            return Task.FromResult<string?>(AttachError);
        }

        var index = Skills.FindIndex(s => s.Id == skillId);
        if (index >= 0)
        {
            var botIds = Skills[index].BotIds.ToList();
            if (attached)
            {
                if (!botIds.Contains(botId))
                {
                    botIds.Add(botId);
                }
            }
            else
            {
                botIds.Remove(botId);
            }

            Skills[index] = Skills[index] with { BotIds = botIds };
        }

        return Task.FromResult<string?>(null);
    }

    public async Task<SkillInstallOutcome> InstallSkillsAsync(Guid spaceId, Guid? botId, Stream zip, CancellationToken cancellationToken)
    {
        Calls.Add($"install-zip {botId}");
        using var copy = new MemoryStream();
        await zip.CopyToAsync(copy, cancellationToken);
        Installed.Add((spaceId, botId, copy.ToArray()));
        return Outcome();
    }

    public Task<SkillInstallOutcome> InstallSkillsFromGitHubAsync(Guid spaceId, Guid? botId, string source, CancellationToken cancellationToken)
    {
        Calls.Add($"install-github {source} {botId}");
        GitHubInstalls.Add((spaceId, botId, source));
        return Task.FromResult(Outcome());
    }

    private SkillInstallOutcome Outcome() =>
        InstallError is not null
            ? new SkillInstallOutcome(InstallError, [], [])
            : new SkillInstallOutcome(null, [], InstallSkipped);
}
