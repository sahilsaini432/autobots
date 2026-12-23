using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Autobots.Api.IntegrationTests;

/// <summary>
/// A small MCP server over streamable HTTP, with one <c>echo</c> tool and one <c>boom</c> tool that fails.
/// With <see cref="RequireOAuth"/> it answers 401 until the client has a token, and it has the OAuth endpoints for that.
/// </summary>
internal sealed class McpTestServer : IAsyncDisposable
{
    public const string Token = "good-token";

    public const string RefreshedToken = "refreshed-token";

    private static readonly string[] Code = ["code"];
    private static readonly string[] GrantTypes = ["authorization_code", "refresh_token"];
    private static readonly string[] Challenges = ["S256"];
    private static readonly string[] AuthMethods = ["none"];

    private readonly WebApplication _app;

    private McpTestServer(WebApplication app, string url, bool requireOAuth)
    {
        _app = app;
        Url = url;
        RequireOAuth = requireOAuth;
    }

    /// <summary>The address of the MCP endpoint.</summary>
    public string Url { get; }

    public bool RequireOAuth { get; }

    public List<string> Calls { get; } = [];

    public List<string> Authorizations { get; } = [];

    /// <summary>The grant type of each request to the token endpoint, in order.</summary>
    public List<string> TokenRequests { get; } = [];

    public static async Task<McpTestServer> StartAsync(bool requireOAuth = false)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        McpTestServer? server = null;

        app.MapPost("/mcp", async (HttpContext http) =>
        {
            var authorization = http.Request.Headers.Authorization.ToString();
            lock (server!.Authorizations)
            {
                server.Authorizations.Add(authorization);
            }

            if (server.RequireOAuth && authorization != $"Bearer {Token}" && authorization != $"Bearer {RefreshedToken}")
            {
                http.Response.StatusCode = 401;
                http.Response.Headers.WWWAuthenticate = $"Bearer resource_metadata=\"{server.Base}/.well-known/oauth-protected-resource\"";
                return;
            }

            var request = JsonNode.Parse(await new StreamReader(http.Request.Body).ReadToEndAsync())!.AsObject();
            var method = (string)request["method"]!;
            if (request["id"] is null)
            {
                http.Response.StatusCode = 202;
                return;
            }

            JsonNode result = method switch
            {
                "initialize" => new JsonObject
                {
                    ["protocolVersion"] = request["params"]!["protocolVersion"]!.DeepClone(),
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                    ["serverInfo"] = new JsonObject { ["name"] = "fake", ["version"] = "1" },
                },
                "tools/list" => new JsonObject
                {
                    ["tools"] = new JsonArray(
                        Tool("echo", "Repeats the message.", new JsonObject { ["message"] = new JsonObject { ["type"] = "string" } }),
                        Tool("boom", "Always fails.", [])),
                },
                "tools/call" => Call(server, request["params"]!.AsObject()),
                _ => new JsonObject(),
            };
            http.Response.ContentType = "application/json";
            await http.Response.WriteAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = request["id"]!.DeepClone(), ["result"] = result }.ToJsonString());
        });
        app.MapDelete("/mcp", () => Results.Ok());

        // The OAuth endpoints. The test sends the code itself, so /authorize is never opened.
        app.MapGet("/.well-known/oauth-protected-resource", () => Results.Json(new
        {
            resource = server!.Url,
            authorization_servers = new[] { server.Base },
        }));
        app.MapGet("/.well-known/oauth-authorization-server", () => Results.Json(new
        {
            issuer = server!.Base,
            authorization_endpoint = server.Base + "/authorize",
            token_endpoint = server.Base + "/token",
            registration_endpoint = server.Base + "/register",
            response_types_supported = Code,
            grant_types_supported = GrantTypes,
            code_challenge_methods_supported = Challenges,
            token_endpoint_auth_methods_supported = AuthMethods,
        }));
        app.MapPost("/register", () => Results.Json(new { client_id = "client-1", token_endpoint_auth_method = "none" }, statusCode: 201));
        app.MapPost("/token", async (HttpContext http) =>
        {
            var body = await new StreamReader(http.Request.Body).ReadToEndAsync();
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var part in body.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var split = part.IndexOf('=');
                if (split > 0)
                {
                    fields[Uri.UnescapeDataString(part[..split])] = Uri.UnescapeDataString(part[(split + 1)..]);
                }
            }

            lock (server!.TokenRequests)
            {
                server.TokenRequests.Add(fields.GetValueOrDefault("grant_type") ?? "");
            }

            return fields.GetValueOrDefault("grant_type") == "refresh_token"
                ? Results.Json(new { access_token = RefreshedToken, token_type = "Bearer", expires_in = 3600, refresh_token = "refresh-2" })
                : Results.Json(new { access_token = Token, token_type = "Bearer", expires_in = 3600, refresh_token = "refresh-1" });
        });

        await app.StartAsync();
        var baseUrl = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().TrimEnd('/');
        server = new McpTestServer(app, baseUrl + "/mcp", requireOAuth);
        return server;
    }

    private string Base => Url[..^"/mcp".Length];

    private static JsonObject Tool(string name, string description, JsonObject properties) => new()
    {
        ["name"] = name,
        ["description"] = description,
        ["inputSchema"] = new JsonObject { ["type"] = "object", ["properties"] = properties },
    };

    private static JsonObject Call(McpTestServer server, JsonObject parameters)
    {
        var name = (string)parameters["name"]!;
        var message = (string?)parameters["arguments"]?["message"] ?? "";
        lock (server.Calls)
        {
            server.Calls.Add($"{name}:{message}");
        }

        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = name == "boom" ? "The tool blew up." : $"echo: {message}" }),
            ["isError"] = name == "boom",
        };
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}
