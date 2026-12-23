namespace Autobots.Agent.Skills;

/// <summary>Settings of skills. The host sets them in the <c>Skills</c> configuration section.</summary>
public sealed class SkillOptions
{
    /// <summary>Search public skill sources. False turns public skill search off.</summary>
    public bool PublicSearch { get; set; } = true;
}
