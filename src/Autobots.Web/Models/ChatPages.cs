using Autobots.Web.Services;

namespace Autobots.Web.Models;

public sealed record ChatRow(ThreadInfo Thread, string BotName);

public sealed record ChatListPage(IReadOnlyList<ChatRow> Chats, string Topic);

public sealed record ChatPage(Guid ThreadId, string BotName, MessageListModel Messages, string Topic);

/// <summary>The messages that the message list shows. <see cref="BotName"/> labels the replies of the bot.</summary>
public sealed record MessageListModel(Guid ThreadId, string BotName, IReadOnlyList<MessageInfo> Messages, RunInfo? Run = null);
