using Autobots.Web.Services;

namespace Autobots.Web.Models;

/// <summary>Values that the bot form shows. <see cref="BotId"/> is null for a new bot.</summary>
public sealed record BotForm(Guid? BotId, string Name, string Description, string Instructions, string Color, string? Error = null, IReadOnlyList<ToolInfo>? Tools = null, bool HasComputer = false)
{
    public static BotForm Empty() => new(null, "", "", "", BotColors.All[0]);

    public static BotForm From(BotInfo bot) => new(bot.Id, bot.Name, bot.Description, bot.Instructions, bot.Color);
}

/// <param name="NeedsModel">True when the account has no model connection yet, so the first step is to add one.</param>
public sealed record BotListPage(IReadOnlyList<BotInfo> Bots, string AccountName, bool NeedsModel = false);
