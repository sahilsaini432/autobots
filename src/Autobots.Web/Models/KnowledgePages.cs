using Autobots.Web.Services;

namespace Autobots.Web.Models;

/// <summary>The facts of one group: the shared facts of the space (no bot), or the facts of one bot.</summary>
public sealed record MemoryGroup(string Title, IReadOnlyList<MemoryFactInfo> Facts);

public sealed record MemoryPage(IReadOnlyList<MemoryGroup> Groups, IReadOnlyList<BotInfo> Bots, string? Error = null);

public sealed record SkillsPage(IReadOnlyList<SkillInfo> Skills, IReadOnlyList<BotInfo> Bots, SkillInput? Draft = null, string? Error = null);
