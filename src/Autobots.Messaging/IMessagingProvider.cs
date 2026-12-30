namespace Autobots.Messaging;

/// <summary>A file that a person sent in the messaging app. The provider gives a URL, not the bytes.</summary>
public sealed record InboundFile(string Name, string ContentType, long SizeBytes, string Url);

/// <param name="MessageId">The id of the message in the messaging app. It makes a repeated delivery idempotent.</param>
/// <param name="ConversationId">The id of the place that the reply goes to, for example a DM channel or a Discord thread.</param>
/// <param name="AuthorName">The display name of the sender. The relay adds it to the text of a group conversation.</param>
/// <param name="IsDirect">True when the conversation has only this person and the bot.</param>
/// <param name="ReplyAddress">Where the app wants the reply, for example a service URL. Null when the conversation id is enough.</param>
public sealed record InboundMessage(
    string MessageId,
    string ConversationId,
    string AuthorName,
    string Text,
    bool IsDirect,
    IReadOnlyList<InboundFile> Files,
    string? ReplyAddress = null);

/// <summary>
/// One messaging app, for example Discord. The core code knows only this interface.
/// A provider hides how it finds the conversation of a message: a mention in a server channel opens a thread, and the thread is the conversation.
/// </summary>
public interface IMessagingProvider
{
    /// <summary>The id of the app in the <see cref="MessagingCatalog"/>.</summary>
    string Id { get; }

    /// <summary>
    /// Checks the credential with the app. Returns the name of the app account. Throws <c>InvalidRequestException</c> when the app refuses the credential.
    /// The credential is one string: an app with one field gets the plain value, and an app with more fields gets a JSON object with the field names and values.
    /// </summary>
    Task<string> VerifyAsync(string credential, CancellationToken cancellationToken);

    /// <summary>Connects to the app and calls <paramref name="onMessage"/> for inbound messages, unless the provider uses webhooks. Returns when ready to send.</summary>
    Task<IMessagingSession> OpenAsync(string credential, Func<InboundMessage, Task> onMessage, CancellationToken cancellationToken);
}

/// <summary>An open connection of one bot. Disposing it closes the connection.</summary>
public interface IMessagingSession : IAsyncDisposable
{
    /// <summary>True when the app ended the connection for good and the session does not connect again by itself.</summary>
    bool IsLost => false;

    /// <summary>Sends text to a conversation. The session splits text that is too long for the app. Discord ignores <paramref name="replyAddress"/>.</summary>
    Task SendAsync(string conversationId, string? replyAddress, string text, CancellationToken cancellationToken);
}
