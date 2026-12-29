using Autobots.Web.Services;

namespace Autobots.Web.Models;

public sealed record ChatRow(ThreadInfo Thread, string BotName);

public sealed record ChatListPage(IReadOnlyList<ChatRow> Chats, string Topic);

/// <param name="Title">The name of the chat that the person set, or null.</param>
/// <param name="BotId">The bot of the chat, or null.</param>
/// <param name="BotColor">The color name of the bot (for example "violet"), or null.</param>
/// <param name="BotDescription">The description of the bot, or an empty string.</param>
/// <param name="GroupId">The group of a group chat, or null.</param>
/// <param name="GroupBots">The bots of the group, in group order, or null.</param>
/// <param name="LeadBotId">The lead bot of the group, or null.</param>
public sealed record ChatPage(Guid ThreadId, string BotName, MessageListModel Messages, string Topic, string? Title = null, Guid? BotId = null, string? BotColor = null, string BotDescription = "", Guid? GroupId = null, IReadOnlyList<BotInfo>? GroupBots = null, Guid? LeadBotId = null);

/// <summary>The power control of the computer of a bot on the chat page.</summary>
/// <param name="Error">The error of the last start or stop, or null.</param>
public sealed record ComputerPower(Guid BotId, bool Running, string? Error);

/// <summary>The messages that the message list shows. <see cref="BotName"/> labels the replies of the bot.</summary>
/// <param name="Bots">The bots by id, for a name and a color by bot id. A missing id shows as a deleted bot.</param>
public sealed record MessageListModel(Guid ThreadId, string BotName, IReadOnlyList<MessageInfo> Messages, RunInfo? Run = null, IReadOnlyDictionary<Guid, BotInfo>? Bots = null);
