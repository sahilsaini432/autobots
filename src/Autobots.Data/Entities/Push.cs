namespace Autobots.Data.Entities;

/// <summary>A browser that gets Web Push messages for an account. The browser push service gives the endpoint and the keys.</summary>
public sealed class PushSubscription
{
    public Guid Id { get; set; } = Ids.New();
    public Guid AccountId { get; set; }
    public required string Endpoint { get; set; }
    public required string P256dh { get; set; }
    public required string Auth { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>What an account wants a push for in one space. No row means a push for all of them.</summary>
public sealed class NotificationSetting
{
    public Guid AccountId { get; set; }
    public Guid SpaceId { get; set; }
    public bool Replies { get; set; } = true;
    public bool Approvals { get; set; } = true;
    public bool Routines { get; set; } = true;
}

/// <summary>The VAPID key pair of this installation. The table has one row, made on first use.</summary>
public sealed class VapidKey
{
    public int Id { get; set; } = 1;
    public required string PublicKey { get; set; }
    /// <summary>The private key under Data Protection.</summary>
    public required string ProtectedPrivateKey { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
