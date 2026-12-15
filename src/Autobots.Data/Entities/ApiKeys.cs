namespace Autobots.Data.Entities;

/// <summary>A long-lived secret that lets a script or CLI act as an account. Only the hash of the secret is stored.</summary>
public sealed class ApiKey
{
    public Guid Id { get; set; } = Ids.New();
    public Guid AccountId { get; set; }
    public required string Name { get; set; }

    /// <summary>The first characters of the secret. The UI shows them so a person can tell keys apart.</summary>
    public required string Prefix { get; set; }

    /// <summary>SHA-256 of the secret, as lower-case hex.</summary>
    public required string SecretHash { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastUsedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}
