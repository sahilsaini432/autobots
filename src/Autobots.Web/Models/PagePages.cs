using Autobots.Web.Services;

namespace Autobots.Web.Models;

public sealed record PageListPage(IReadOnlyList<PageSummaryInfo> Pages);

/// <param name="Html">The rendered page.</param>
/// <param name="ShareUrl">The public link while the page is shared, for its owner.</param>
/// <param name="Topic">The live topic of the chat of the page. The view reads the page again when the chat changes.</param>
public sealed record PageView(Guid Id, string Title, int Version, string Html, Guid? ThreadId, string? ShareUrl, string? Topic, bool Public, string? Error = null);
