using Autobots.Data.Entities;
using Autobots.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Autobots.Agent.Integrations;

/// <summary>
/// The secret part of an integration: what a person typed (headers, environment) and what the OAuth flow saved.
/// It is stored as one encrypted text in <see cref="Integration.EncryptedConfig"/>.
/// </summary>
public sealed class McpServerConfig
{
    /// <summary>For a stdio server: the program.</summary>
    [JsonProperty("command")]
    public string? Command { get; set; }

    [JsonProperty("args")]
    public List<string> Args { get; set; } = [];

    /// <summary>The environment of a stdio server. The server does not get the environment of this process.</summary>
    [JsonProperty("env")]
    public Dictionary<string, string> Env { get; set; } = [];

    /// <summary>The headers that go with each request to a remote server, for example a bearer token.</summary>
    [JsonProperty("headers")]
    public Dictionary<string, string> Headers { get; set; } = [];

    /// <summary>What the OAuth flow saved. Null until a person allows the access.</summary>
    [JsonProperty("oauth")]
    public McpOAuthState? OAuth { get; set; }

    public static McpServerConfig Read(Integration integration, SecretProtector protector) =>
        string.IsNullOrEmpty(integration.EncryptedConfig)
            ? new McpServerConfig()
            : JsonConvert.DeserializeObject<McpServerConfig>(protector.Unprotect(integration.EncryptedConfig)) ?? new McpServerConfig();

    public void Write(Integration integration, SecretProtector protector) =>
        integration.EncryptedConfig = protector.Protect(JsonConvert.SerializeObject(this));
}

/// <summary>The OAuth client of this install at the server, and the tokens of the person who allowed the access.</summary>
public sealed class McpOAuthState
{
    [JsonProperty("clientId")]
    public string? ClientId { get; set; }

    [JsonProperty("clientSecret")]
    public string? ClientSecret { get; set; }

    [JsonProperty("token")]
    public JObject? Token { get; set; }
}
