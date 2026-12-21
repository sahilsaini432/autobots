using Autobots.Web.Services;

namespace Autobots.Web.Models;

public sealed record ChatRow(ThreadInfo Thread, string BotName);

public sealed record ChatListPage(IReadOnlyList<ChatRow> Chats, string Topic);

/// <param name="Title">The name of the chat that the person set, or null.</param>
/// <param name="BotId">The bot of the chat, or null.</param>
/// <param name="BotColor">The color name of the bot (for example "violet"), or null.</param>
/// <param name="BotDescription">The description of the bot, or an empty string.</param>
public sealed record ChatPage(Guid ThreadId, string BotName, MessageListModel Messages, string Topic, string? Title = null, Guid? BotId = null, string? BotColor = null, string BotDescription = "");

/// <summary>The messages that the message list shows. <see cref="BotName"/> labels the replies of the bot.</summary>
public sealed record MessageListModel(Guid ThreadId, string BotName, IReadOnlyList<MessageInfo> Messages, RunInfo? Run = null);
