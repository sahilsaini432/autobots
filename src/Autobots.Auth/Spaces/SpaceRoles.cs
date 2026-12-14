namespace Autobots.Auth.Spaces;

public static class SpaceRoles
{
    public const string Owner = "owner";
    public const string Admin = "admin";
    public const string Member = "member";

    public const string PersonalKind = "personal";
    public const string TeamKind = "team";

    /// <summary>Higher rank means more power. An unknown role has rank 0.</summary>
    public static int Rank(string? role) => role switch
    {
        Owner => 3,
        Admin => 2,
        Member => 1,
        _ => 0,
    };

    public static bool IsValid(string? role) => Rank(role) > 0;
}
