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

/// <summary>
/// A CLI sign-in with a device code. The CLI keeps the device code and waits; the person enters the user code in the
/// web app and allows it. Then the row holds a new API key until the CLI takes it once.
/// </summary>
public sealed class DeviceLogin
{
    public Guid Id { get; set; } = Ids.New();
    /// <summary>The SHA-256 hash of the device code, hex. The code itself is only with the CLI.</summary>
    public required string DeviceCodeHash { get; set; }
    /// <summary>Eight letters without the dash, upper case.</summary>
    public required string UserCode { get; set; }
    /// <summary><c>pending</c>, <c>allowed</c> or <c>denied</c>.</summary>
    public string State { get; set; } = "pending";
    public Guid? AccountId { get; set; }
    /// <summary>The new API key under Data Protection, until the CLI takes it.</summary>
    public string? ProtectedKey { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
