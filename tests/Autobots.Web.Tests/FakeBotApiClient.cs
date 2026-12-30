using Autobots.Web.Services;

namespace Autobots.Web.Tests;

/// <summary>A fake bot API for the web tests. It keeps bots in memory and records the calls.</summary>
internal sealed class FakeBotApiClient : IBotApiClient
{
    public List<BotInfo> Bots { get; } = [];

    public List<string> Calls { get; } = [];

    public string? CreateError { get; set; }

    public BotInput? Created { get; private set; }

    public Task<IReadOnlyList<BotInfo>> ListAsync(Guid spaceId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<BotInfo>>(Bots.ToList());

    public Task<BotResult> GetAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken) =>
        Task.FromResult(Bots.FirstOrDefault(b => b.Id == botId) is { } bot ? new BotResult(true, null, bot) : Missing());

    public Task<BotResult> CreateAsync(Guid spaceId, BotInput input, CancellationToken cancellationToken)
    {
        Calls.Add($"create {spaceId} {input.Name}");
        Created = input;
        if (CreateError is not null)
        {
            return Task.FromResult(new BotResult(false, CreateError));
        }

        var bot = new BotInfo(Guid.NewGuid(), input.Name, input.Description, input.Instructions, input.Color, input.UsesComputer == true,
            ModelConnectionId: input.ModelConnectionId, ModelId: input.ModelId);
        Bots.Add(bot);
        return Task.FromResult(new BotResult(true, null, bot));
    }

    public Task<BotResult> UpdateAsync(Guid spaceId, Guid botId, BotInput input, CancellationToken cancellationToken)
    {
        Calls.Add($"update {botId} {input.Name}");
        var index = Bots.FindIndex(b => b.Id == botId);
        if (index < 0)
        {
            return Task.FromResult(Missing());
        }

        Bots[index] = new BotInfo(botId, input.Name, input.Description, input.Instructions, input.Color, input.UsesComputer ?? Bots[index].UsesComputer,
            ModelConnectionId: input.ModelConnectionId, ModelId: input.ModelId);
        return Task.FromResult(new BotResult(true, null, Bots[index]));
    }

    public Task<BotResult> DeleteAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken)
    {
        Calls.Add($"delete {botId}");
        return Task.FromResult(Bots.RemoveAll(b => b.Id == botId) > 0 ? new BotResult(true, null) : Missing());
    }

    public List<ToolInfo> Tools { get; } =
    [
        new("web_fetch", "Fetch a page.", true, false),
        new("web_search", "Search the web.", false, false),
    ];

    public Task<IReadOnlyList<ToolInfo>> ListToolsAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ToolInfo>>(Tools.ToList());

    public Task<bool> SetAskFirstAsync(Guid spaceId, Guid botId, string tool, bool askFirst, CancellationToken cancellationToken)
    {
        Calls.Add($"ask-first {tool} {askFirst}");
        var index = Tools.FindIndex(t => t.Name == tool);
        Tools[index] = Tools[index] with { AskFirst = askFirst };
        return Task.FromResult(true);
    }

    public List<SecretInfo> Secrets { get; } = [];

    public List<(string Name, string Value)> SetSecrets { get; } = [];

    public Task<IReadOnlyList<SecretInfo>> ListSecretsAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SecretInfo>>(Secrets.ToList());

    public Task<string?> SetSecretAsync(Guid spaceId, Guid botId, string name, string value, CancellationToken cancellationToken)
    {
        SetSecrets.Add((name, value));
        if (string.IsNullOrWhiteSpace(value))
        {
            return Task.FromResult<string?>("The value is empty.");
        }

        Secrets.RemoveAll(s => s.Name == name);
        Secrets.Add(new SecretInfo(name, DateTimeOffset.UtcNow));
        return Task.FromResult<string?>(null);
    }

    public Task<bool> DeleteSecretAsync(Guid spaceId, Guid botId, string name, CancellationToken cancellationToken)
    {
        Calls.Add($"delete-secret {name}");
        return Task.FromResult(Secrets.RemoveAll(s => s.Name == name) > 0);
    }

    private static BotResult Missing() => new(false, "This bot is not available.", Missing: true);
}
