namespace Autobots.Messaging;

/// <summary>A file that a person sent in the messaging app. The provider gives a URL, not the bytes.</summary>
public sealed record InboundFile(string Name, string ContentType, long SizeBytes, string Url);

/// <param name="MessageId">The id of the message in the messaging app. It makes a repeated delivery idempotent.</param>
/// <param name="ConversationId">The id of the place that the reply goes to, for example a DM channel or a Discord thread.</param>
/// <param name="AuthorName">The display name of the sender. The relay adds it to the text of a group conversation.</param>
/// <param name="IsDirect">True when the conversation has only this person and the bot.</param>
public sealed record InboundMessage(
    string MessageId,
    string ConversationId,
    string AuthorName,
    string Text,
    bool IsDirect,
    IReadOnlyList<InboundFile> Files);

/// <summary>
/// One messaging app, for example Discord. The core code knows only this interface.
/// A provider hides how it finds the conversation of a message: a mention in a server channel opens a thread, and the thread is the conversation.
/// </summary>
public interface IMessagingProvider
{
    /// <summary>The id of the app in the <see cref="MessagingCatalog"/>.</summary>
    string Id { get; }

    /// <summary>Checks the credential with the app. Returns the name of the app account. Throws <c>InvalidRequestException</c> when the app refuses the credential.</summary>
    Task<string> VerifyAsync(string credential, CancellationToken cancellationToken);

    /// <summary>Connects to the app and calls <paramref name="onMessage"/> for each message that is for the bot. It returns when the connection is ready.</summary>
    Task<IMessagingSession> OpenAsync(string credential, Func<InboundMessage, Task> onMessage, CancellationToken cancellationToken);
}

/// <summary>An open connection of one bot. Disposing it closes the connection.</summary>
public interface IMessagingSession : IAsyncDisposable
{
    /// <summary>Sends text to a conversation. The session splits text that is too long for the app.</summary>
    Task SendAsync(string conversationId, string text, CancellationToken cancellationToken);
}
