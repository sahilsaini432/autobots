using Autobots.Web.Services;

namespace Autobots.Web.Models;

/// <summary>One row of the integration list. <see cref="Tested"/> holds the result of a test that this request ran.</summary>
public sealed record IntegrationRow(IntegrationInfo Integration, IntegrationTestInfo? Tested = null);

/// <summary>The integration page: what is connected, and what a person can add.</summary>
public sealed record IntegrationListPage(
    IReadOnlyList<IntegrationRow> Integrations,
    IReadOnlyList<CatalogIntegrationInfo> Catalog,
    IReadOnlyList<BotInfo> Bots,
    string? Error = null,
    string? Notice = null,
    bool DomainSearch = false);

/// <summary>The form that imports from a GitHub repository, and the result of the last import.</summary>
public sealed record IntegrationImportPage(string Source = "", GitHubImportOutcome? Outcome = null);

/// <summary>The results of a search by domain.</summary>
public sealed record IntegrationSearchPage(string Query, IReadOnlyList<CatalogResultInfo> Results, string? Error = null);

/// <summary>The form that adds a server by its address. <see cref="Draft"/> keeps what the user typed when a save fails.</summary>
public sealed record IntegrationFormPage(IntegrationInput? Draft = null, string? Error = null);

/// <summary>One connector: its tools, from a test, and the bots that use it.</summary>
public sealed record IntegrationDetailPage(
    IntegrationInfo Integration,
    IReadOnlyList<BotInfo> Bots,
    IntegrationTestInfo? Tested = null,
    string? Error = null,
    string? Notice = null);
