using Autobots.Web.Services;

namespace Autobots.Web.Models;

/// <summary>
/// Values that the bot form shows. <see cref="BotId"/> is null for a new bot.
/// <see cref="ComputersOffered"/> is true when the space has a computer provider. Then the form shows the Computer switch.
/// <see cref="TemplateId"/> is the template of a new bot, or null for a blank bot.
/// <see cref="Secrets"/> are the secret names of the bot. Values are never part of the form.
/// </summary>
public sealed record BotForm(
    Guid? BotId, string Name, string Description, string Instructions, string Color, string? Error = null,
    IReadOnlyList<ToolInfo>? Tools = null, bool ComputersOffered = false, bool UsesComputer = false, string? TemplateId = null,
    IReadOnlyList<SecretInfo>? Secrets = null)
{
    public static BotForm Empty() => new(null, "", "", "", BotColors.All[0]);

    public static BotForm From(BotInfo bot) => new(bot.Id, bot.Name, bot.Description, bot.Instructions, bot.Color, UsesComputer: bot.UsesComputer);
}

/// <param name="NeedsModel">True when the account has no model connection yet, so the first step is to add one.</param>
public sealed record BotListPage(IReadOnlyList<BotInfo> Bots, string AccountName, bool NeedsModel = false);
