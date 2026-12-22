using System.Net;
using Autobots.Agent;
using Autobots.Agent.Integrations;
using Autobots.Api.Integrations;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Autobots.Data.Persistence;
using Autobots.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;

namespace Autobots.Api.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public sealed class McpTests(ApiFixture api)
{
    private sealed record Chat(HttpClient Client, string SpaceId, string BotId, Guid ThreadId);

    private async Task<Chat> NewChatAsync()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = (await client.GetTokenAsync("/api/spaces")).Items().First().Prop("id").Str()!;
        var bot = await client.PostJsonAsync($"/api/spaces/{spaceId}/bots", new { name = "Helper", instructions = "Be brief.", color = "blue" });
        var botId = (await bot.Content.ReadTokenAsync()).Prop("id").Str()!;
        var thread = await client.PostJsonAsync($"/api/spaces/{spaceId}/threads", new { botId });
        return new Chat(client, spaceId, botId, Guid.Parse((await thread.Content.ReadTokenAsync()).Prop("id").Str()!));
    }

    private static async Task<string> AddAsync(Chat chat, string name, McpTestServer server, object? headers = null)
    {
        var response = await chat.Client.PostJsonAsync($"/api/spaces/{chat.SpaceId}/integrations", new { name, transport = "http", url = server.Url, headers });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadTokenAsync()).Prop("id").Str()!;
    }

    private static async Task<JToken> TestAsync(Chat chat, string integrationId)
    {
        var response = await chat.Client.PostAsync($"/api/spaces/{chat.SpaceId}/integrations/{integrationId}/test", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadTokenAsync();
    }

    private static async Task AttachAsync(Chat chat, string integrationId)
    {
        var response = await chat.Client.PutAsync($"/api/spaces/{chat.SpaceId}/bots/{chat.BotId}/integrations/{integrationId}", null);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private async Task SendAndWaitAsync(Chat chat, string text)
    {
        var response = await chat.Client.PostJsonAsync($"/api/spaces/{chat.SpaceId}/threads/{chat.ThreadId}/messages", new { text });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        await api.Services.GetRequiredService<RunHost>().WhenIdleAsync();
    }

    private static async Task<List<JToken>> CallsAsync(Chat chat) =>
        [.. (await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/threads/{chat.ThreadId}/messages"))
            .Items().SelectMany(m => m.Prop("blocks").Items()).Where(b => b.Prop("type").Str() == "tool_call")];

    private FakeModel ModelThatCalls(string tool, string message) =>
        Script(call => call.Index == 0
            ? FakeModel.ToolCall(tool, new() { ["message"] = message })
            : FakeModel.Text($"Result: {ToolTests.ResultOf(call)}"));

    private FakeModel Script(Func<FakeCall, IAsyncEnumerable<Microsoft.Extensions.AI.ChatResponseUpdate>> script)
    {
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = script;
        return api.Model;
    }

    [Fact]
    public async Task The_bot_calls_the_tool_of_an_attached_server_and_the_chat_shows_the_result()
    {
        await using var server = await McpTestServer.StartAsync();
        var chat = await NewChatAsync();
        var id = await AddAsync(chat, "Demo Server", server);
        var test = await TestAsync(chat, id);
        Assert.Equal("ok", test.Prop("status").Str());
        Assert.Equal(["echo", "boom"], test.Prop("tools").Items().Select(t => t.Str()));
        await AttachAsync(chat, id);
        ModelThatCalls("Demo_Server__echo", "hi there");

        await SendAndWaitAsync(chat, "Echo hi there.");

        var call = (await CallsAsync(chat)).Single();
        Assert.Equal("Demo_Server__echo", call.Prop("name").Str());
        Assert.Equal("done", call.Prop("status").Str());
        Assert.Equal("echo: hi there", call.Prop("result").Str());
        Assert.Contains("echo:hi there", server.Calls);
        // The model saw the tool and its text.
        var offered = api.Model.Calls[0].Options!.Tools!.Select(t => t.Name).ToList();
        Assert.Contains("Demo_Server__echo", offered);
        Assert.Contains("Demo_Server__boom", offered);

        // The bot form lists the tool, so a person can ask first.
        var tools = await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/bots/{chat.BotId}/tools");
        Assert.Contains(tools.Items(), t => t.Prop("name").Str() == "Demo_Server__echo" && t.Prop("available").Bool());
    }

    [Fact]
    public async Task A_tool_that_fails_gives_an_error_that_the_model_can_read()
    {
        await using var server = await McpTestServer.StartAsync();
        var chat = await NewChatAsync();
        var id = await AddAsync(chat, "Demo Server", server);
        await AttachAsync(chat, id);
        ModelThatCalls("Demo_Server__boom", "");

        await SendAndWaitAsync(chat, "Break it.");

        var call = (await CallsAsync(chat)).Single();
        Assert.Equal("error", call.Prop("status").Str());
        Assert.Equal("The tool blew up.", call.Prop("result").Str());
    }

    [Fact]
    public async Task A_detached_server_gives_no_tools_and_a_server_that_is_down_does_not_stop_the_run()
    {
        var chat = await NewChatAsync();
        await using (var server = await McpTestServer.StartAsync())
        {
            var id = await AddAsync(chat, "Demo Server", server);
            await AttachAsync(chat, id);
            var detach = await chat.Client.DeleteAsync($"/api/spaces/{chat.SpaceId}/bots/{chat.BotId}/integrations/{id}");
            Assert.Equal(HttpStatusCode.NoContent, detach.StatusCode);
            api.Model.Use(_ => FakeModel.Tokens("Hi."));
            await SendAndWaitAsync(chat, "Hello");
            Assert.DoesNotContain(api.Model.Calls[0].Options!.Tools!, t => t.Name.StartsWith("Demo_Server", StringComparison.Ordinal));
            await AttachAsync(chat, id);
        }

        // The server is stopped now. The test says so, and a run goes on without its tools.
        var integrations = await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/integrations");
        var down = await TestAsync(chat, integrations.Items().Single().Prop("id").Str()!);
        Assert.Equal("error", down.Prop("status").Str());
        Assert.False(string.IsNullOrEmpty(down.Prop("error").Str()));
        api.Model.Use(_ => FakeModel.Tokens("Still here."));
        await SendAndWaitAsync(chat, "Hello again");
        Assert.DoesNotContain(api.Model.Calls[0].Options!.Tools!, t => t.Name.StartsWith("Demo_Server", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_header_reaches_the_server_and_its_value_is_never_given_back_or_stored_as_plain_text()
    {
        await using var server = await McpTestServer.StartAsync();
        var chat = await NewChatAsync();

        var id = await AddAsync(chat, "Keyed", server, new Dictionary<string, string> { ["Authorization"] = "Bearer secret-key-123" });
        await TestAsync(chat, id);

        Assert.Contains("Bearer secret-key-123", server.Authorizations);
        var list = await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/integrations");
        Assert.DoesNotContain("secret-key-123", list.ToString(), StringComparison.Ordinal);
        Assert.Equal(["Authorization"], list.Items().Single().Prop("headerNames").Items().Select(h => h.Str()));
        await using var scope = api.Services.CreateAsyncScope();
        var row = await scope.ServiceProvider.GetRequiredService<AutobotsDbContext>().Integrations.SingleAsync(i => i.Id == Guid.Parse(id));
        Assert.DoesNotContain("secret-key-123", row.EncryptedConfig, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_server_that_needs_oauth_waits_for_the_person_then_works_for_runs()
    {
        await using var server = await McpTestServer.StartAsync(requireOAuth: true);
        var chat = await NewChatAsync();
        var id = await AddAsync(chat, "Secure", server);

        // A run cannot wait for a person, so before the person allows the access the bot has no tools of this server.
        await AttachAsync(chat, id);
        api.Model.Use(_ => FakeModel.Tokens("Hi."));
        await SendAndWaitAsync(chat, "Hello");
        Assert.DoesNotContain(api.Model.Calls[0].Options!.Tools!, t => t.Name.StartsWith("Secure", StringComparison.Ordinal));

        var first = await TestAsync(chat, id);
        Assert.Equal("needs-auth", first.Prop("status").Str());
        var authorization = new Uri(first.Prop("authorizationUrl").Str()!);
        Assert.StartsWith(server.Url[..^"/mcp".Length], authorization.ToString(), StringComparison.Ordinal);
        Assert.Contains($"/integrations/{id}/oauth/callback", Uri.UnescapeDataString(authorization.Query), StringComparison.Ordinal);

        // The OAuth server sent the person back with a code. The web app passes it on.
        var done = await chat.Client.PostJsonAsync($"/api/spaces/{chat.SpaceId}/integrations/{id}/oauth", new { code = "code-1" });
        Assert.Equal(HttpStatusCode.NoContent, done.StatusCode);
        await WaitForAsync(async () => (await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/integrations")).Items().Single().Prop("authorized").Bool());

        // The tokens are saved, so the next test needs no person.
        var second = await TestAsync(chat, id);
        Assert.Equal("ok", second.Prop("status").Str());
        Assert.Contains($"Bearer {McpTestServer.Token}", server.Authorizations);
        ModelThatCalls("Secure__echo", "secret");
        await SendAndWaitAsync(chat, "Echo secret.");
        Assert.Equal("echo: secret", (await CallsAsync(chat)).Single().Prop("result").Str());

        // A second code has no connection that waits for it.
        var late = await chat.Client.PostJsonAsync($"/api/spaces/{chat.SpaceId}/integrations/{id}/oauth", new { code = "code-2" });
        Assert.Equal(HttpStatusCode.BadRequest, late.StatusCode);
    }

    [Fact]
    public async Task An_oauth_client_id_of_the_person_replaces_dynamic_registration_and_the_secret_is_stored_encrypted()
    {
        await using var server = await McpTestServer.StartAsync(requireOAuth: true);
        var chat = await NewChatAsync();
        var response = await chat.Client.PostJsonAsync($"/api/spaces/{chat.SpaceId}/integrations",
            new { name = "Own app", transport = "http", url = server.Url, oauthClientId = "my-client", oauthClientSecret = "my-client-secret" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await response.Content.ReadTokenAsync()).Prop("id").Str()!;

        var result = await TestAsync(chat, id);

        Assert.Equal("needs-auth", result.Prop("status").Str());
        Assert.Contains("client_id=my-client", result.Prop("authorizationUrl").Str(), StringComparison.Ordinal);
        Assert.DoesNotContain("my-client-secret", result.ToString(), StringComparison.Ordinal);
        await using var scope = api.Services.CreateAsyncScope();
        var row = await scope.ServiceProvider.GetRequiredService<AutobotsDbContext>().Integrations.SingleAsync(i => i.Id == Guid.Parse(id));
        Assert.DoesNotContain("my-client-secret", row.EncryptedConfig, StringComparison.Ordinal);

        var orphan = await chat.Client.PostJsonAsync($"/api/spaces/{chat.SpaceId}/integrations",
            new { name = "Secret only", transport = "http", url = server.Url, oauthClientSecret = "x" });
        Assert.Equal(HttpStatusCode.BadRequest, orphan.StatusCode);
    }

    [Fact]
    public async Task Search_by_domain_is_off_until_the_host_names_a_catalog_and_then_returns_the_surfaces_with_an_auth_mode()
    {
        var chat = await NewChatAsync();
        var path = $"/api/spaces/{chat.SpaceId}/integrations";
        var options = api.Services.GetRequiredService<McpOptions>();
        Assert.False((await chat.Client.GetTokenAsync($"{path}/capabilities")).Prop("domainSearch").Bool());
        Assert.Equal(HttpStatusCode.NotFound, (await chat.Client.GetAsync($"{path}/catalog/search?q=example.com")).StatusCode);

        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var catalog = builder.Build();
        string? seen = null;
        catalog.MapGet("/catalog/api/search", (HttpContext http) =>
        {
            seen = http.Request.QueryString.Value;
            return Results.Json(new
            {
                results = new object[]
                {
                    new
                    {
                        domain = "example.com",
                        name = "Example",
                        description = "Things.",
                        url = "https://example.com",
                        surfaces = new object[]
                        {
                            new { kind = "mcp", slug = "example-mcp", url = "https://example.com/mcp", auth = new { kind = "oauth2" } },
                            new { kind = "openapi", slug = "example-api", url = "https://example.com/openapi.json", auth = new { kind = "oauth2", header = "X-Key: abc" } },
                            new { kind = "cli", slug = "example-cli", url = "https://example.com/cli" },
                        },
                    },
                    new { domain = "", name = "Broken" },
                },
            });
        });
        await catalog.StartAsync();
        options.CatalogUrl = catalog.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First() + "/catalog";
        try
        {
            Assert.True((await chat.Client.GetTokenAsync($"{path}/capabilities")).Prop("domainSearch").Bool());
            var result = (await chat.Client.GetTokenAsync($"{path}/catalog/search?q=example.com")).Items().Single();

            Assert.Equal("?q=example.com&limit=8", seen);
            var surfaces = result.Prop("surfaces").Items().ToList();
            Assert.Equal(["mcp", "openapi"], surfaces.Select(s => s.Prop("kind").Str()));
            Assert.Equal("oauth", surfaces[0].Prop("auth").Prop("type").Str());
            Assert.Equal("header", surfaces[1].Prop("auth").Prop("type").Str());
            Assert.Equal("X-Key", surfaces[1].Prop("auth").Prop("headerName").Str());
            Assert.Equal(HttpStatusCode.BadRequest, (await chat.Client.GetAsync($"{path}/catalog/search?q=a")).StatusCode);
        }
        finally
        {
            options.CatalogUrl = null;
        }
    }

    [Fact]
    public async Task A_github_import_adds_the_skills_and_the_remote_servers_of_a_repository_and_reports_what_it_skipped()
    {
        const string sha = "0123456789abcdef0123456789abcdef01234567";
        const string tree = "89abcdef0123456789abcdef0123456789abcdef";
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var github = builder.Build();
        github.MapGet("/repos/acme/kit/commits", () => Results.Json(new[] { new { sha, commit = new { tree = new { sha = tree } } } }));
        github.MapGet($"/repos/acme/kit/git/trees/{tree}", () => Results.Json(new
        {
            truncated = false,
            tree = new object[]
            {
                new { path = "skills/greet/SKILL.md", type = "blob", mode = "100644", size = 90 },
                new { path = "skills/greet/notes.md", type = "blob", mode = "100644", size = 10 },
                new { path = "skills/greet/run.sh", type = "blob", mode = "100644", size = 10 },
                new { path = ".mcp.json", type = "blob", mode = "100644", size = 200 },
            },
        }));
        github.MapGet($"/acme/kit/{sha}/skills/greet/SKILL.md", () => Results.Text("---\nname: greeter\ndescription: \"Says hello.\"\n---\nSay hello to the person.\n"));
        github.MapGet($"/acme/kit/{sha}/skills/greet/notes.md", () => Results.Text("Notes."));
        github.MapGet($"/acme/kit/{sha}/skills/greet/run.sh", () => Results.Text("#!/bin/sh\necho hi\n"));
        github.MapGet($"/acme/kit/{sha}/.mcp.json", () => Results.Text("""
            {"mcpServers":{"remote":{"url":"https://example.com/mcp","headers":{"X-Key":"abc"}},"local":{"command":"npx","args":["-y","local-pkg"]},"secret":{"command":"npx","args":["-y","secret-pkg"],"env":{"API_KEY":"${API_KEY}"}}}}
            """));
        await github.StartAsync();
        var address = github.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        var options = api.Services.GetRequiredService<GitHubImportOptions>();
        (options.ApiUrl, options.RawUrl) = (address, address);
        try
        {
            var chat = await NewChatAsync();
            var path = $"/api/spaces/{chat.SpaceId}";
            var response = await chat.Client.PostJsonAsync($"{path}/integrations/github-import", new { source = "acme/kit" });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var result = await response.Content.ReadTokenAsync();
            Assert.Equal(["greeter"], result.Prop("skills").Items().Select(i => i.Str()));
            Assert.Equal(["remote", "local"], result.Prop("servers").Items().Select(i => i.Str()));
            Assert.Equal("The server secret needs a value for API_KEY. Add it by hand.", result.Prop("skipped").Items().Single().Str());

            var skill = (await chat.Client.GetTokenAsync($"{path}/skills")).Items().Single();
            Assert.Equal("Says hello.", skill.Prop("description").Str());
            Assert.Equal("Say hello to the person.", skill.Prop("instructions").Str());
            Assert.Equal(["notes.md", "run.sh"], skill.Prop("files").Items().Select(i => i.Str()));
            var integrations = (await chat.Client.GetTokenAsync($"{path}/integrations")).Items().ToList();
            Assert.Contains(integrations, i => i.Prop("name").Str() == "remote");
            var local = Assert.Single(integrations, i => i.Prop("name").Str() == "local");
            Assert.Equal("computer", local.Prop("transport").Str());
            Assert.Equal("npx", local.Prop("command").Str());
            Assert.DoesNotContain("local-pkg", string.Join('\n', integrations.Select(i => i.ToString())), StringComparison.Ordinal);

            // A second import adds nothing that exists already.
            var again = await (await chat.Client.PostJsonAsync($"{path}/integrations/github-import", new { source = "acme/kit" })).Content.ReadTokenAsync();
            Assert.Empty(again.Prop("skills").Items());
            Assert.Empty(again.Prop("servers").Items());

            Assert.Equal(HttpStatusCode.BadRequest, (await chat.Client.PostJsonAsync($"{path}/integrations/github-import", new { source = "acme/../kit" })).StatusCode);
        }
        finally
        {
            (options.ApiUrl, options.RawUrl) = (new GitHubImportOptions().ApiUrl, new GitHubImportOptions().RawUrl);
        }
    }

    private static async Task<WebApplication> StartApiServerAsync(List<string> seen)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        app.MapGet("/openapi.json", () => Results.Text("""
            {
              "openapi": "3.0.0",
              "servers": [{ "url": "https://elsewhere.example/v1" }],
              "paths": {
                "/pets/{id}": { "get": { "operationId": "getPet", "summary": "Reads a pet.",
                  "parameters": [{ "name": "id", "in": "path", "required": true, "schema": { "type": "string" } }, { "name": "verbose", "in": "query", "schema": { "type": "boolean" } }] } },
                "/pets": { "post": { "operationId": "createPet", "requestBody": { "required": true, "content": { "application/json": { "schema": { "$ref": "#/components/schemas/Pet" } } } } } }
              },
              "components": { "schemas": { "Pet": { "type": "object", "properties": { "name": { "type": "string" } } } } }
            }
            """, "application/json"));
        app.MapGet("/pets/{id}", (string id, bool? verbose, HttpContext http) =>
        {
            seen.Add($"GET /pets/{id} verbose={verbose} key={http.Request.Headers["X-Key"]}");
            return Results.Json(new { id, name = "rex" });
        });
        app.MapPost("/pets", async (HttpContext http) =>
        {
            seen.Add($"POST /pets {await new StreamReader(http.Request.Body).ReadToEndAsync()}");
            return Results.Json(new { created = true });
        });
        app.MapPost("/graphql", async (HttpContext http) =>
        {
            var body = Newtonsoft.Json.Linq.JObject.Parse(await new StreamReader(http.Request.Body).ReadToEndAsync());
            var query = (string)body["query"]!;
            seen.Add($"GRAPHQL key={http.Request.Headers["X-Key"]}");
            if (query.Contains("__schema", StringComparison.Ordinal))
            {
                return Results.Text("""
                    {"data":{"__schema":{"queryType":{"name":"Query"},"mutationType":{"name":"Mutation"},"types":[
                      {"kind":"OBJECT","name":"Query","fields":[{"name":"hello","args":[],"type":{"kind":"SCALAR","name":"String"}}],"inputFields":null},
                      {"kind":"OBJECT","name":"Mutation","fields":[{"name":"reset","args":[],"type":{"kind":"SCALAR","name":"Boolean"}}],"inputFields":null}]}}}
                    """, "application/json");
            }

            return Results.Text("""{"data":{"hello":"world"}}""", "application/json");
        });
        await app.StartAsync();
        return app;
    }

    private static string AddressOf(WebApplication app) => app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();

    [Fact]
    public async Task An_openapi_document_gives_one_tool_for_each_operation_and_a_call_uses_the_headers_and_the_host_of_the_document()
    {
        List<string> seen = [];
        await using var server = await StartApiServerAsync(seen);
        var chat = await NewChatAsync();
        var response = await chat.Client.PostJsonAsync($"/api/spaces/{chat.SpaceId}/integrations",
            new { name = "Pets", transport = "openapi", url = $"{AddressOf(server)}/openapi.json", headers = new Dictionary<string, string> { ["X-Key"] = "k1" } });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await response.Content.ReadTokenAsync()).Prop("id").Str()!;

        var test = await TestAsync(chat, id);
        Assert.Equal("ok", test.Prop("status").Str());
        Assert.Equal(["Pets__getPet", "Pets__createPet"], test.Prop("tools").Items().Select(t => t.Str()));

        await AttachAsync(chat, id);
        Script(call => call.Index == 0
            ? FakeModel.ToolCall("Pets__getPet", new() { ["id"] = "7", ["verbose"] = true })
            : FakeModel.Text($"Result: {ToolTests.ResultOf(call)}"));
        await SendAndWaitAsync(chat, "Read pet 7.");

        var call = (await CallsAsync(chat)).Single();
        Assert.Equal("done", call.Prop("status").Str());
        Assert.StartsWith("200", call.Prop("result").Str(), StringComparison.Ordinal);
        Assert.Contains("rex", call.Prop("result").Str(), StringComparison.Ordinal);
        // The document named another host. The call still went to the host of the document, with the header.
        Assert.Equal(["GET /pets/7 verbose=True key=k1"], seen);
        var schema = api.Model.Calls[0].Options!.Tools!.Single(t => t.Name == "Pets__createPet");
        Assert.Contains("\"name\"", ((Microsoft.Extensions.AI.AIFunctionDeclaration)schema).JsonSchema.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_graphql_endpoint_gives_a_query_and_a_mutation_tool_and_a_bad_document_is_reported()
    {
        List<string> seen = [];
        await using var server = await StartApiServerAsync(seen);
        var chat = await NewChatAsync();
        var response = await chat.Client.PostJsonAsync($"/api/spaces/{chat.SpaceId}/integrations",
            new { name = "Gql", transport = "graphql", url = $"{AddressOf(server)}/graphql", headers = new Dictionary<string, string> { ["X-Key"] = "k2" } });
        var id = (await response.Content.ReadTokenAsync()).Prop("id").Str()!;

        var test = await TestAsync(chat, id);
        Assert.Equal(["Gql__query", "Gql__mutation"], test.Prop("tools").Items().Select(t => t.Str()));

        await AttachAsync(chat, id);
        Script(call => call.Index == 0
            ? FakeModel.ToolCall("Gql__query", new() { ["query"] = "{ hello }" })
            : FakeModel.Text($"Result: {ToolTests.ResultOf(call)}"));
        await SendAndWaitAsync(chat, "Say hello.");
        Assert.Contains("world", (await CallsAsync(chat)).Single().Prop("result").Str(), StringComparison.Ordinal);
        Assert.Contains("GRAPHQL key=k2", seen);

        var bad = await chat.Client.PostJsonAsync($"/api/spaces/{chat.SpaceId}/integrations",
            new { name = "Broken", transport = "openapi", url = $"{AddressOf(server)}/pets/1" });
        var broken = await TestAsync(chat, (await bad.Content.ReadTokenAsync()).Prop("id").Str()!);
        Assert.Equal("error", broken.Prop("status").Str());
    }

    [Fact]
    public async Task An_integration_has_a_unique_name_and_a_stranger_cannot_use_it_and_a_delete_removes_it()
    {
        await using var server = await McpTestServer.StartAsync();
        var chat = await NewChatAsync();
        var id = await AddAsync(chat, "Demo", server);
        var duplicate = await chat.Client.PostJsonAsync($"/api/spaces/{chat.SpaceId}/integrations", new { name = "demo", transport = "http", url = server.Url });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        var bad = await chat.Client.PostJsonAsync($"/api/spaces/{chat.SpaceId}/integrations", new { name = "Bad", transport = "http", url = "not a url" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var (stranger, _, _) = await TestAccounts.SignUpAsync(api);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.GetAsync($"/api/spaces/{chat.SpaceId}/integrations")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.PostAsync($"/api/spaces/{chat.SpaceId}/integrations/{id}/test", null)).StatusCode);

        var removed = await chat.Client.DeleteAsync($"/api/spaces/{chat.SpaceId}/integrations/{id}");
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Empty((await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/integrations")).Items());
    }

    [Fact]
    public async Task The_catalog_fills_an_integration()
    {
        var chat = await NewChatAsync();

        var catalog = await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/integrations/catalog");
        var entries = catalog.Items().ToArray();
        Assert.Equal(entries.Length, entries.Select(c => c.Prop("id").Str()).Distinct(StringComparer.Ordinal).Count());
        Assert.All(entries.Where(c => c.Prop("transport").Str() == "http"), c =>
            Assert.True(Uri.TryCreate(c.Prop("url").Str(), UriKind.Absolute, out var url) && url.Scheme == "https"));
        Assert.Contains(entries, c => c.Prop("id").Str() == "everything");
        Assert.Contains(entries, c => c.Prop("id").Str() == "google-calendar" && c.Prop("url").Str() == "https://calendarmcp.googleapis.com/mcp/v1");
        Assert.Contains(entries, c => c.Prop("id").Str() == "context7" && c.Prop("url").Str() == "https://mcp.context7.com/mcp");

        var response = await chat.Client.PostJsonAsync($"/api/spaces/{chat.SpaceId}/integrations", new { catalogId = "everything" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadTokenAsync();
        Assert.Equal("stdio", created.Prop("transport").Str());
        Assert.Equal("npx", created.Prop("command").Str());
    }

    private static async Task WaitForAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The condition did not become true in time.");
            await Task.Delay(50);
        }
    }
}
