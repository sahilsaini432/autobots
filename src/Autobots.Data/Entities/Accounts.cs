using Microsoft.AspNetCore.Identity;

namespace Autobots.Data.Entities;

/// <summary>A person who signs in. Identity owns the email, password hash and security stamp.</summary>
public sealed class Account : IdentityUser<Guid>
{
    public Account() => Id = Ids.New();

    public string Name { get; set; } = "";
    public bool IsAdmin { get; set; }
    public string TimeZone { get; set; } = "UTC";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class Space
{
    public Guid Id { get; set; } = Ids.New();
    public required string Name { get; set; }
    public bool IsDefault { get; set; }
    public Guid? CreatedByAccountId { get; set; }
    /// <summary>The provider of new computers in the space, for example <c>docker</c> or <c>kubernetes</c>. Null means the default of the server.</summary>
    public string? ComputerProvider { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class SpaceMember
{
    public Guid SpaceId { get; set; }
    public Guid AccountId { get; set; }
    /// <summary>One of <c>owner</c>, <c>admin</c>, <c>member</c>.</summary>
    public string Role { get; set; } = "member";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
