using Newtonsoft.Json.Linq;

namespace Autobots.Data.Entities;

public sealed class Computer
{
    public Guid Id { get; set; } = Ids.New();
    public Guid SpaceId { get; set; }
    /// <summary><c>docker</c>.</summary>
    public required string Kind { get; set; }
    /// <summary><c>team</c> (shared by the bots that point to it) or <c>private</c> (made for one bot).</summary>
    public string Scope { get; set; } = "private";
    /// <summary><c>created</c>, <c>running</c> or <c>stopped</c>.</summary>
    public string State { get; set; } = "created";
    /// <summary>The handle of the provider: the container name.</summary>
    public string? ExternalId { get; set; }
    /// <summary>The hash of the setup that the computer has. Null until a setup runs.</summary>
    public string? SetupHash { get; set; }
    /// <summary>Names on the computer that belong to a person. Entries look like <c>skill:pdf</c> and <c>server:context7</c>.</summary>
    public List<string>? TakenNames { get; set; }
    /// <summary>When a tool last used the computer. The idle stop reads it.</summary>
    public DateTimeOffset? LastUsedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class Screen
{
    public Guid Id { get; set; } = Ids.New();
    public Guid ComputerId { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public int Generation { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Lets one account control the screen of a computer at a time. The id of the row is the control
/// token: the supervisor and the screen capability carry it, and the gateway maps it to the
/// control socket of the screen. A screen page renews the lease while the person watches.
/// </summary>
public sealed class ScreenControlLease
{
    public Guid Id { get; set; } = Ids.New();
    public Guid ComputerId { get; set; }
    /// <summary>The account that holds the screen. The id of the row is the control token.</summary>
    public Guid AccountId { get; set; }
    /// <summary>The lease ends at this time; a heartbeat from the screen page renews it.</summary>
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class BackupJob
{
    public Guid Id { get; set; } = Ids.New();
    /// <summary>Null means the whole install.</summary>
    public Guid? SpaceId { get; set; }
    public required string Kind { get; set; }
    public string Status { get; set; } = "queued";
    public string? StorageKey { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class Experiment
{
    /// <summary>Registered key. The first variant is the control.</summary>
    public required string Key { get; set; }
    public JArray Variants { get; set; } = new();
    public bool Enabled { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>A row that lets one process at a time own a key. See <see cref="Persistence.LeaseRules"/>.</summary>
public sealed class Lease
{
    public required string Key { get; set; }
    /// <summary>Higher than the fence of every earlier holder of the key.</summary>
    public long Fence { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}
