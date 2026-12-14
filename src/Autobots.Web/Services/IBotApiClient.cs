namespace Autobots.Web.Services;

/// <param name="Color">An avatar color name from <see cref="BotColors"/>. It can be empty.</param>
public sealed record BotInfo(Guid Id, string Name, string Description, string Instructions, string Color);

/// <summary>The settings that the bot form edits. The API replaces all settings of a bot on save.</summary>
public sealed record BotInput(string Name, string Description, string Instructions, string Color);

/// <summary>The outcome of a bot call. <see cref="Missing"/> is true when the bot or the access is gone.</summary>
public sealed record BotResult(bool Succeeded, string? Error, BotInfo? Bot = null, bool Missing = false);

public static class BotColors
{
    public static readonly IReadOnlyList<string> All = ["slate", "red", "orange", "green", "teal", "blue", "violet", "pink"];
}

/// <summary>The web reaches the bot API only through this interface, so tests can use a fake.</summary>
public interface IBotApiClient
{
    /// <summary>Returns the active bots of a space. Returns an empty list when the API cannot answer.</summary>
    Task<IReadOnlyList<BotInfo>> ListAsync(Guid spaceId, CancellationToken cancellationToken);

    Task<BotResult> GetAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken);

    Task<BotResult> CreateAsync(Guid spaceId, BotInput input, CancellationToken cancellationToken);

    Task<BotResult> UpdateAsync(Guid spaceId, Guid botId, BotInput input, CancellationToken cancellationToken);

    Task<BotResult> ArchiveAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken);
}
