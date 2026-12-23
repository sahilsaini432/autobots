using System.Globalization;
using Autobots.Auth;
using Discord;
using Discord.Net;
using Discord.Rest;
using Discord.WebSocket;
using Microsoft.Extensions.Logging;

namespace Autobots.Messaging.Discord;

/// <summary>
/// Reads <c>Messaging:Discord</c>. The message content intent is off by default because Discord treats it as privileged.
/// Without it a bot still reads DMs and messages that mention it or reply to it.
/// </summary>
public sealed class DiscordOptions
{
    public bool MessageContentIntent { get; set; }
}

/// <summary>
/// The Discord provider. A DM is one conversation. A mention in a server channel opens a thread on the message, and the thread is the conversation.
/// A message in a thread is for the bot when it mentions the bot, replies to it, or the bot made the thread and the content intent is on.
/// </summary>
public sealed partial class DiscordProvider(DiscordOptions options, ILogger<DiscordProvider> logger) : IMessagingProvider
{
    public const int MessageLimit = 2000;
    private const int ThreadNameLimit = 80;
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(30);

    public string Id => MessagingCatalog.Discord;

    public async Task<string> VerifyAsync(string credential, CancellationToken cancellationToken)
    {
        using var client = new DiscordRestClient();
        try
        {
            await client.LoginAsync(TokenType.Bot, credential);
            return client.CurrentUser.Username;
        }
        catch (Exception e) when (e is HttpException or ArgumentException)
        {
            throw new InvalidRequestException("Discord did not accept this bot token.");
        }
    }

    public async Task<IMessagingSession> OpenAsync(string credential, Func<InboundMessage, Task> onMessage, CancellationToken cancellationToken)
    {
        var intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.DirectMessages;
        if (options.MessageContentIntent)
        {
            intents |= GatewayIntents.MessageContent;
        }

        var client = new DiscordSocketClient(new DiscordSocketConfig { GatewayIntents = intents });
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Ready += () =>
        {
            ready.TrySetResult();
            return Task.CompletedTask;
        };
        // A handler that blocks the gateway delays heartbeats, so each message runs on its own task.
        client.MessageReceived += message =>
        {
            _ = Task.Run(() => HandleAsync(client, message, onMessage), CancellationToken.None);
            return Task.CompletedTask;
        };
        try
        {
            await client.LoginAsync(TokenType.Bot, credential);
            await client.StartAsync();
            await ready.Task.WaitAsync(ReadyTimeout, cancellationToken);
        }
        catch
        {
            await client.DisposeAsync();
            throw;
        }

        return new DiscordSession(client);
    }

    private async Task HandleAsync(DiscordSocketClient client, SocketMessage message, Func<InboundMessage, Task> onMessage)
    {
        try
        {
            if (message is not SocketUserMessage { Author.IsBot: false } user)
            {
                return;
            }

            var self = client.CurrentUser.Id;
            var addressed = user.MentionedUsers.Any(u => u.Id == self);
            var (conversationId, direct) = user.Channel switch
            {
                SocketDMChannel dm => (dm.Id, true),
                SocketThreadChannel thread when addressed || (options.MessageContentIntent && thread.Owner?.Id == self) => (thread.Id, false),
                SocketTextChannel channel when addressed => (await OpenThreadAsync(channel, user), false),
                _ => (0UL, false),
            };
            if (conversationId == 0)
            {
                return;
            }

            var text = user.Content.Replace($"<@{self}>", "", StringComparison.Ordinal).Replace($"<@!{self}>", "", StringComparison.Ordinal).Trim();
            var files = user.Attachments
                .Select(a => new InboundFile(a.Filename, a.ContentType ?? "application/octet-stream", a.Size, a.Url))
                .ToList();
            await onMessage(new InboundMessage(
                user.Id.ToString(CultureInfo.InvariantCulture),
                conversationId.ToString(CultureInfo.InvariantCulture),
                user.Author is IGuildUser { Nickname: { Length: > 0 } nick } ? nick : user.Author.GlobalName ?? user.Author.Username,
                text,
                direct,
                files));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            LogHandleFailed(logger, e);
        }
    }

    private static async Task<ulong> OpenThreadAsync(SocketTextChannel channel, SocketUserMessage message)
    {
        var name = message.CleanContent.ReplaceLineEndings(" ").Trim();
        name = name.Length == 0 ? "Chat" : name.Length <= ThreadNameLimit ? name : name[..ThreadNameLimit];
        var thread = await channel.CreateThreadAsync(name, ThreadType.PublicThread, ThreadArchiveDuration.OneDay, message);
        return thread.Id;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A Discord message could not be handled.")]
    private static partial void LogHandleFailed(ILogger logger, Exception e);

    private sealed class DiscordSession(DiscordSocketClient client) : IMessagingSession
    {
        public async Task SendAsync(string conversationId, string? replyAddress, string text, CancellationToken cancellationToken)
        {
            var channel = await client.GetChannelAsync(ulong.Parse(conversationId, CultureInfo.InvariantCulture)) as IMessageChannel
                ?? throw new InvalidOperationException("The Discord channel is not available.");
            foreach (var chunk in TextChunks.Split(text, MessageLimit))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await channel.SendMessageAsync(chunk, allowedMentions: AllowedMentions.None);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await client.StopAsync();
            await client.DisposeAsync();
        }
    }
}
