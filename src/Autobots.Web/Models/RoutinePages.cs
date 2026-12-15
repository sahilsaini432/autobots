using Autobots.Web.Services;

namespace Autobots.Web.Models;

public sealed record RoutineRow(RoutineInfo Routine, string BotName);

/// <summary>The routine list and the form. <see cref="Draft"/> keeps what the user typed when a save fails.</summary>
public sealed record RoutineListPage(IReadOnlyList<RoutineRow> Routines, IReadOnlyList<BotInfo> Bots, RoutineInput? Draft = null, string? Error = null);
