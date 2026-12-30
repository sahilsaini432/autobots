namespace Autobots.Data.Entities;

/// <summary>
/// The link between one bot and one messaging app account, for example a Discord bot token.
/// A bot has at most one connection for each provider.
/// </summary>
public sealed class MessagingConnection
{
    public Guid Id { get; set; } = Ids.New();
    public Guid SpaceId { get; set; }
    public Guid BotId { get; set; }
    /// <summary>The account that connected the bot. Threads that start in the messaging app belong to this account.</summary>
    public Guid AccountId { get; set; }
    /// <summary>The id of the provider, for example <c>discord</c>. See the messaging catalog.</summary>
    public required string Provider { get; set; }
    /// <summary>The credential of the app account, encrypted. It is never sent to a client.</summary>
    public required string EncryptedCredential { get; set; }
    /// <summary>The name of the app account, for example the Discord bot user name.</summary>
    public required string ExternalName { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// One place in the messaging app, such as a DM or a Discord thread, that maps to one chat thread.
/// <see cref="DeliveredSeq"/> is the last message of the thread that the process already handled, so a restart sends no reply twice.
/// </summary>
public sealed class MessagingConversation
{
    public Guid Id { get; set; } = Ids.New();
    public Guid ConnectionId { get; set; }
    /// <summary>The id of the place in the messaging app. It is the target of a reply.</summary>
    public required string ExternalId { get; set; }
    public Guid ThreadId { get; set; }
    /// <summary>Where the app wants the reply, for example a service URL. Null when the external id is enough.</summary>
    public string? ReplyAddress { get; set; }
    public bool IsDirect { get; set; }
    public string? DirectName { get; set; }
    public bool NotificationsEnabled { get; set; }
    public int DeliveredSeq { get; set; } = -1;
    /// <summary>The <c>updated_at</c> of the last run that caused a notice.</summary>
    public DateTimeOffset NoticedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
