namespace Autobots.Agent.Integrations;

/// <param name="Command">For a stdio server: the program that starts it. Null for a remote server.</param>
public sealed record CatalogIntegration(string Id, string Name, string Description, string Transport, string? Url, string? Command = null, IReadOnlyList<string>? Args = null);

/// <summary>
/// The MCP servers that a person can add with one click. This is product data: a new server is a new row here.
/// A person can also add any other server by its address.
/// </summary>
public static class IntegrationCatalog
{
    public const string Http = "http";
    public const string Stdio = "stdio";

    public static readonly IReadOnlyList<CatalogIntegration> All =
    [
        new("everything", "Everything (test server)", "The reference server of the MCP project. It has an echo tool and other sample tools.", Stdio, null, "npx", ["-y", "@modelcontextprotocol/server-everything"]),
        new("notion", "Notion", "Read and write the pages of a Notion workspace.", Http, "https://mcp.notion.com/mcp"),
        new("linear", "Linear", "Find and update issues in Linear.", Http, "https://mcp.linear.app/mcp"),
        new("sentry", "Sentry", "Read the errors of a Sentry project.", Http, "https://mcp.sentry.dev/mcp"),
    ];

    public static CatalogIntegration? Find(string? id) => All.FirstOrDefault(i => i.Id == id);
}
