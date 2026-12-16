using Autobots.Web.Services;

namespace Autobots.Web.Models;

/// <summary>One tab of the admin area. Only the list of the open tab is set.</summary>
public sealed record AdminPage(
    string Tab,
    Guid CurrentAccountId,
    string? Search = null,
    string? Error = null,
    IReadOnlyList<AdminAccount>? Accounts = null,
    IReadOnlyList<AdminSpace>? Spaces = null,
    IReadOnlyList<AdminRun>? Runs = null,
    IReadOnlyList<AdminComputer>? Computers = null,
    IReadOnlyList<AdminExperiment>? Experiments = null)
{
    public static readonly IReadOnlyList<(string Id, string Name)> Tabs =
        [("accounts", "Accounts"), ("spaces", "Spaces"), ("runs", "Runs"), ("computers", "Computers"), ("experiments", "Experiments")];

    public static readonly IReadOnlyList<string> RunStatuses = ["queued", "running", "waiting", "completed", "failed", "cancelled"];
}
