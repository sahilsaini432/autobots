using Autobots.Web.Services;

namespace Autobots.Web.Tests;

/// <summary>A fake integration API for the web tests. It keeps integrations in memory and records the calls.</summary>
internal sealed class FakeIntegrationApiClient : IIntegrationApiClient
{
    public List<IntegrationInfo> Integrations { get; } = [];

    public List<string> Calls { get; } = [];

    public string? CreateError { get; set; }

    public string? AttachError { get; set; }

    public int ListCalls { get; private set; }

    public IntegrationTestInfo TestResult { get; set; } = new("ok", null, ["echo"], null);

    public Task<IReadOnlyList<IntegrationInfo>> ListAsync(Guid spaceId, CancellationToken cancellationToken)
    {
        ListCalls++;
        return Task.FromResult<IReadOnlyList<IntegrationInfo>>(Integrations.ToList());
    }

    public Task<IReadOnlyList<CatalogIntegrationInfo>> CatalogAsync(Guid spaceId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<CatalogIntegrationInfo>>([
            new("notion", "Notion", "Pages."),
            new("context7", "Context7", "Current library documentation."),
        ]);

    public bool DomainSearch { get; set; }

    public Task<GitHubImportOutcome> ImportFromGitHubAsync(Guid spaceId, string source, CancellationToken cancellationToken)
    {
        Calls.Add($"import {source}");
        return Task.FromResult(source.Contains("bad", StringComparison.Ordinal)
            ? new GitHubImportOutcome(false, "This repository, or this reference, was not found.")
            : new GitHubImportOutcome(true, null, "acme/kit", ["greeter"], ["remote"], ["The server local runs a local program. Only remote servers can be imported."]));
    }

    public Task<bool> DomainSearchAsync(Guid spaceId, CancellationToken cancellationToken) => Task.FromResult(DomainSearch);

    public Task<CatalogSearchResult> SearchCatalogAsync(Guid spaceId, string query, CancellationToken cancellationToken)
    {
        Calls.Add($"search {query}");
        return Task.FromResult(new CatalogSearchResult(true, [new("example.com", "Example", "Things.", null,
            [new("mcp", "example-mcp", "https://example.com/mcp", "header", "X-Key", null), new("openapi", "example-api", "https://example.com/o.json", null, null, null)])], null));
    }

    public Task<IntegrationResult> CreateAsync(Guid spaceId, IntegrationInput input, CancellationToken cancellationToken)
    {
        if (input.Type == "computer")
        {
            Calls.Add($"create {input.Name} computer {input.Command} {string.Join(" ", input.Args ?? [])} {string.Join(",", (input.Env ?? new Dictionary<string, string>()).Select(p => $"{p.Key}={p.Value}"))}");
        }
        else
        {
            Calls.Add($"create {input.CatalogId} {input.Name} {input.Url} {input.AccessToken}");
        }

        if (CreateError is not null)
        {
            return Task.FromResult(new IntegrationResult(false, CreateError));
        }

        Integrations.Add(input.Type == "computer"
            ? new IntegrationInfo(Guid.NewGuid(), input.Name, "computer", null, input.Command, false, [])
            : new IntegrationInfo(Guid.NewGuid(), input.Name, "http", input.Url, null, false, []));
        return Task.FromResult(new IntegrationResult(true, null));
    }

    public Task<IntegrationResult> DeleteAsync(Guid spaceId, Guid integrationId, CancellationToken cancellationToken)
    {
        Calls.Add($"delete {integrationId}");
        return Task.FromResult(Integrations.RemoveAll(i => i.Id == integrationId) > 0 ? new IntegrationResult(true, null) : new IntegrationResult(false, "Gone.", Missing: true));
    }

    public Task<IntegrationTestInfo?> TestAsync(Guid spaceId, Guid integrationId, CancellationToken cancellationToken)
    {
        Calls.Add($"test {integrationId}");
        return Task.FromResult<IntegrationTestInfo?>(Integrations.Any(i => i.Id == integrationId) ? TestResult : null);
    }

    public Task<IntegrationResult> CompleteOAuthAsync(Guid spaceId, Guid integrationId, string code, CancellationToken cancellationToken)
    {
        Calls.Add($"oauth {integrationId} {code}");
        return Task.FromResult(new IntegrationResult(true, null));
    }

    public Task<IntegrationResult> SetAttachedAsync(Guid spaceId, Guid botId, Guid integrationId, bool attached, CancellationToken cancellationToken)
    {
        Calls.Add($"attach {botId} {integrationId} {attached}");
        if (AttachError is not null)
        {
            return Task.FromResult(new IntegrationResult(false, AttachError));
        }

        var index = Integrations.FindIndex(i => i.Id == integrationId);
        if (index >= 0)
        {
            var botIds = Integrations[index].BotIds.ToList();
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

            Integrations[index] = Integrations[index] with { BotIds = botIds };
        }

        return Task.FromResult(new IntegrationResult(true, null));
    }
}
