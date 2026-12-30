namespace Autobots.Web.Services;

/// <param name="Color">A color name from <see cref="BotColors"/> or a custom <c>#rrggbb</c> value. It can be empty.</param>
/// <param name="UsesComputer">True when the bot gets a computer of its own on its first computer tool call.</param>
/// <param name="ComputerRunning">True when the computer of the bot runs. Null when the bot has no computer.</param>
/// <param name="ModelConnectionId">The connection whose model the bot uses. Null means the main model of the account.</param>
/// <param name="ModelId">The model the bot uses. The API sends it only with a connection.</param>
public sealed record BotInfo(Guid Id, string Name, string Description, string Instructions, string Color, bool UsesComputer = false, bool? ComputerRunning = null, Guid? ModelConnectionId = null, string? ModelId = null);

/// <summary>The settings that the bot form edits. The API replaces all settings of a bot on save.</summary>
/// <param name="UsesComputer">Null keeps the current choice of the bot. A new bot has no computer then.</param>
/// <param name="ModelConnectionId">The connection whose model the bot uses. Null means the main model of the account.</param>
/// <param name="ModelId">The model the bot uses with this connection. Null means the main model of the account.</param>
/// <param name="ComputerImage">The image of the computer of a new bot. Null means the default image. A save of a bot that exists does not send it.</param>
public sealed record BotInput(string Name, string Description, string Instructions, string Color, bool? UsesComputer = null, Guid? ModelConnectionId = null, string? ModelId = null, string? ComputerImage = null);

/// <summary>The outcome of a bot call. <see cref="Missing"/> is true when the bot or the access is gone.</summary>
public sealed record BotResult(bool Succeeded, string? Error, BotInfo? Bot = null, bool Missing = false);

/// <summary>A tool that a bot can use. <see cref="Available"/> is false when the tool is off until the host sets it up.</summary>
public sealed record ToolInfo(string Name, string Description, bool Available, bool AskFirst);

/// <summary>A secret of a bot. The value never leaves the API, so only the name is shown.</summary>
public sealed record SecretInfo(string Name, DateTimeOffset CreatedAt);

public static class BotColors
{
    public static readonly IReadOnlyList<string> All = ["slate", "red", "orange", "green", "teal", "blue", "violet", "pink"];

    /// <summary>Returns true for a <c>#rrggbb</c> value. Only such a value can go into a style attribute.</summary>
    public static bool IsCustom(string? color) => color is ['#', .. var hex] && hex.Length == 6 && hex.All(char.IsAsciiHexDigit);

    public static bool IsValid(string? color) => IsCustom(color) || All.Contains(color ?? "");

    /// <summary>The CSS class of a bot color. An empty or unknown color shows as the first color.</summary>
    public static string CssClass(string? color) => IsCustom(color) ? "c-custom" : "c-" + (IsValid(color) ? color : All[0]);

    /// <summary>The CSS variables of a custom color, or null. A light color gets dark text so the letter stays readable.</summary>
    public static string? CssStyle(string? color)
    {
        if (!IsCustom(color))
        {
            return null;
        }

        var rgb = Convert.FromHexString(color.AsSpan(1));
        var light = (0.299 * rgb[0]) + (0.587 * rgb[1]) + (0.114 * rgb[2]) > 150;
        return $"--bot: {color}; --bot-ink: {(light ? "#111" : "#fff")}";
    }
}

/// <summary>The web reaches the bot API only through this interface, so tests can use a fake.</summary>
public interface IBotApiClient
{
    /// <summary>Returns the active bots of a space. Returns an empty list when the API cannot answer.</summary>
    Task<IReadOnlyList<BotInfo>> ListAsync(Guid spaceId, CancellationToken cancellationToken);

    Task<BotResult> GetAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken);

    Task<BotResult> CreateAsync(Guid spaceId, BotInput input, CancellationToken cancellationToken);

    Task<BotResult> UpdateAsync(Guid spaceId, Guid botId, BotInput input, CancellationToken cancellationToken);

    Task<BotResult> DeleteAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken);

    /// <summary>Returns the tools of a bot. Returns an empty list when the API cannot answer.</summary>
    Task<IReadOnlyList<ToolInfo>> ListToolsAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken);

    Task<bool> SetAskFirstAsync(Guid spaceId, Guid botId, string tool, bool askFirst, CancellationToken cancellationToken);

    /// <summary>Returns the secret names of a bot. Returns an empty list when the API cannot answer.</summary>
    Task<IReadOnlyList<SecretInfo>> ListSecretsAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken);

    /// <summary>Adds or replaces a secret. Returns null on success, else the error text for the person.</summary>
    Task<string?> SetSecretAsync(Guid spaceId, Guid botId, string name, string value, CancellationToken cancellationToken);

    Task<bool> DeleteSecretAsync(Guid spaceId, Guid botId, string name, CancellationToken cancellationToken);
}
