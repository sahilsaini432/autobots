namespace Autobots.Agent.Integrations;

/// <summary>Settings of the MCP client. The host sets them in the <c>Mcp</c> configuration section.</summary>
public sealed class McpOptions
{
    /// <summary>
    /// A stdio server is a program that this process starts, with the rights of this process. It is off until the host turns it on.
    /// A host that is open to people it does not trust leaves it off.
    /// </summary>
    public bool AllowStdio { get; set; }

    /// <summary>The address that an OAuth server sends the person back to. It points to the web app. Empty turns OAuth off.</summary>
    public string? OAuthRedirectBase { get; set; }

    /// <summary>The address of a catalog that finds the integrations of a domain. Empty turns search by domain off.</summary>
    public string? CatalogUrl { get; set; }

    /// <summary>The address of the MCP Registry. Empty turns registry search off.</summary>
    public string RegistryUrl { get; set; } = "https://registry.modelcontextprotocol.io";

    /// <summary>How long a connection stays open after the last use.</summary>
    public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>How long a person has to allow the access at an OAuth server.</summary>
    public TimeSpan OAuthTimeout { get; set; } = TimeSpan.FromMinutes(10);

    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(60);
}
