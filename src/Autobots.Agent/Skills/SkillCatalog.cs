namespace Autobots.Agent.Skills;

/// <param name="Owner">The owner of the repository on GitHub.</param>
/// <param name="Repo">The name of the repository on GitHub.</param>
public sealed record SkillCatalogEntry(string Owner, string Repo);

/// <summary>
/// The public skill repositories that find_extensions searches. This is product data: a new repository is a new row here.
/// </summary>
public static class SkillCatalog
{
    public static readonly IReadOnlyList<SkillCatalogEntry> All =
    [
        new("anthropics", "skills"),
    ];
}
