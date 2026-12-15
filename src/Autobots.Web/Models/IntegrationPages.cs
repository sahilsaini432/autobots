using Autobots.Web.Services;

namespace Autobots.Web.Models;

/// <summary>One row of the integration list. <see cref="Tested"/> holds the result of a test that this request ran.</summary>
public sealed record IntegrationRow(IntegrationInfo Integration, IntegrationTestInfo? Tested = null);

/// <summary>The integration page. <see cref="Draft"/> keeps what the user typed when a save fails.</summary>
public sealed record IntegrationListPage(
    IReadOnlyList<IntegrationRow> Integrations,
    IReadOnlyList<CatalogIntegrationInfo> Catalog,
    IReadOnlyList<BotInfo> Bots,
    IntegrationInput? Draft = null,
    string? Error = null,
    string? Notice = null);
