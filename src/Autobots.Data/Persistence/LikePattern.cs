namespace Autobots.Data.Persistence;

/// <summary>Makes text safe for <c>LIKE</c> and <c>ILIKE</c>: the wildcards in it match only themselves.</summary>
public static class LikePattern
{
    public static string Escape(string text) => text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
