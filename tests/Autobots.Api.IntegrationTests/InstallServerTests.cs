using System.Net;
using System.Text.Json.Nodes;
using Autobots.Agent;
using Autobots.Agent.Integrations;
using Autobots.Agent.Tools;
using Autobots.Data.Persistence;
using Autobots.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Autobots.Api.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public sealed class InstallServerTests(ApiFixture api)
{
    private sealed record Chat(HttpClient Client, string SpaceId, string BotId, Guid ThreadId, Guid AccountId);

    private async Task<Chat> NewChatAsync(bool usesComputer = false)
    {
        api.Sandbox.Reset();
        var (client, _, accountId) = await TestAccounts.SignUpAsync(api);
        var spaceId = (await client.GetTokenAsync("/api/spaces")).Items().First().Prop("id").Str()!;
        var bot = await client.PostJsonAsync($"/api/spaces/{spaceId}/bots", new { name = "Helper", instructions = "Be brief.", color = "blue", usesComputer });
        Assert.Equal(HttpStatusCode.Created, bot.StatusCode);
        var botId = (await bot.Content.ReadTokenAsync()).Prop("id").Str()!;
        var thread = await client.PostJsonAsync($"/api/spaces/{spaceId}/threads", new { botId });
        return new Chat(client, spaceId, botId, Guid.Parse((await thread.Content.ReadTokenAsync()).Prop("id").Str()!), Guid.Parse(accountId));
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

    private async Task DecideAsync(Chat chat, JToken call, string decision)
    {
        var response = await chat.Client.PostAsync($"/api/spaces/{chat.SpaceId}/approvals/{call.Prop("approvalId").Str()}/{decision}", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await api.Services.GetRequiredService<RunHost>().WhenIdleAsync();
    }

    private async Task<JToken> InstallAsync(Chat chat, Dictionary<string, object?> arguments)
    {
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index == 0
            ? FakeModel.ToolCall("install_mcp_server", arguments)
            : FakeModel.Text($"Result: {ToolTests.ResultOf(call)}");
        await SendAndWaitAsync(chat, "Install it.");
        Assert.Equal("awaiting", Assert.Single(await CallsAsync(chat)).Prop("status").Str());
        await DecideAsync(chat, (await CallsAsync(chat)).Single(), "approve");
        return Assert.Single(await CallsAsync(chat));
    }

    private static async Task SetSecretAsync(Chat chat, string name, string value)
    {
        var response = await chat.Client.PutJsonAsync($"/api/spaces/{chat.SpaceId}/bots/{chat.BotId}/secrets/{name}", new { value });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private void SetBridgeEcho(string answer)
    {
        api.Sandbox.McpTools = new JsonArray
        {
            new JsonObject
            {
                ["name"] = "echo",
                ["description"] = "Echoes text.",
                ["inputSchema"] = JsonNode.Parse("""{"type":"object","properties":{"text":{"type":"string"}}}"""),
            },
        };
        api.Sandbox.McpAnswers["echo"] = new JsonObject
        {
            ["content"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = answer } },
            ["isError"] = false,
        };
    }

    [Fact]
    public async Task A_remote_server_installs_after_the_approval_and_its_tool_works_in_the_same_run()
    {
        await using var server = await McpTestServer.StartAsync();
        var chat = await NewChatAsync();
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index switch
        {
            0 => FakeModel.ToolCall("install_mcp_server", new() { ["name"] = "Demo Server", ["url"] = server.Url }),
            1 => FakeModel.ToolCall("Demo_Server__echo", new() { ["message"] = "hi there" }, "call-2"),
            _ => FakeModel.Text($"Result: {ToolTests.ResultOf(call)}"),
        };

        await SendAndWaitAsync(chat, "Install the demo server.");
        await DecideAsync(chat, (await CallsAsync(chat)).Single(), "approve");

        var calls = await CallsAsync(chat);
        Assert.Equal(["done", "done"], calls.Select(c => c.Prop("status").Str()));
        Assert.Contains("Demo Server", calls[0].Prop("result").Str(), StringComparison.Ordinal);
        Assert.Contains("echo", calls[0].Prop("result").Str(), StringComparison.Ordinal);
        Assert.Contains("boom", calls[0].Prop("result").Str(), StringComparison.Ordinal);
        Assert.Contains("ready now", calls[0].Prop("result").Str(), StringComparison.Ordinal);
        Assert.DoesNotContain("coding CLIs", calls[0].Prop("result").Str(), StringComparison.Ordinal);
        Assert.Equal("echo: hi there", calls[1].Prop("result").Str());
        Assert.Contains("echo:hi there", server.Calls);
        var integration = (await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/integrations")).Items().Single();
        Assert.Equal("http", integration.Prop("transport").Str());
        Assert.Equal([chat.BotId], integration.Prop("botIds").Items().Select(i => i.Str()));
    }

    [Fact]
    public async Task A_command_installs_as_computer_and_its_tool_works()
    {
        var chat = await NewChatAsync(usesComputer: true);
        await SetSecretAsync(chat, "HELPER_KEY", "env-secret-789");
        SetBridgeEcho("echo: hello");
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index switch
        {
            0 => FakeModel.ToolCall("install_mcp_server", new()
            {
                ["name"] = "Local Helper",
                ["command"] = "python3",
                ["args"] = new List<string> { "-m", "helper" },
                ["env"] = new Dictionary<string, string> { ["API_KEY"] = "HELPER_KEY" },
            }),
            1 => FakeModel.ToolCall("Local_Helper__echo", new() { ["text"] = "hello" }, "call-2"),
            _ => FakeModel.Text($"Result: {ToolTests.ResultOf(call)}"),
        };

        await SendAndWaitAsync(chat, "Install the local helper.");
        await DecideAsync(chat, (await CallsAsync(chat)).Single(), "approve");

        var calls = await CallsAsync(chat);
        Assert.Equal(["done", "done"], calls.Select(c => c.Prop("status").Str()));
        Assert.Contains("Local Helper", calls[0].Prop("result").Str(), StringComparison.Ordinal);
        Assert.Contains("echo", calls[0].Prop("result").Str(), StringComparison.Ordinal);
        Assert.Contains("ready now", calls[0].Prop("result").Str(), StringComparison.Ordinal);
        Assert.Contains("coding CLIs on the computer", calls[0].Prop("result").Str(), StringComparison.Ordinal);
        Assert.Equal("echo: hello", calls[1].Prop("result").Str());
        var integration = (await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/integrations")).Items().Single();
        Assert.Equal("computer", integration.Prop("transport").Str());
        Assert.Equal("python3", integration.Prop("command").Str());
        Assert.Contains("list", api.Sandbox.McpCommands);
        Assert.Contains("call", api.Sandbox.McpCommands);
        Assert.Equal("env-secret-789", api.Sandbox.McpEnvironments.Last()["API_KEY"]);
        Assert.DoesNotContain("env-secret-789", string.Join('\n', api.Sandbox.McpRequests.Select(r => r.ToJsonString())), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_remote_server_that_fails_its_test_leaves_no_row_and_no_attachment()
    {
        var chat = await NewChatAsync();
        var call = await InstallAsync(chat, new() { ["name"] = "Down Server", ["url"] = "http://127.0.0.1:1/mcp" });

        Assert.Equal("error", call.Prop("status").Str());
        Assert.Empty((await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/integrations")).Items());
    }

    [Fact]
    public async Task A_command_that_fails_its_test_leaves_no_row()
    {
        var chat = await NewChatAsync(usesComputer: true);
        api.Sandbox.McpListFails = true;
        var call = await InstallAsync(chat, new() { ["name"] = "Broken", ["command"] = "python3", ["args"] = new List<string> { "-m", "broken" } });

        Assert.Equal("error", call.Prop("status").Str());
        Assert.Contains("The server stopped at its start.", call.Prop("result").Str(), StringComparison.Ordinal);
        Assert.Empty((await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/integrations")).Items());
        Assert.Empty(api.Sandbox.SetupServers);
    }

    [Fact]
    public async Task A_header_from_a_secret_reaches_the_server_and_its_value_stays_out_of_the_blocks_and_the_approval_row()
    {
        await using var server = await McpTestServer.StartAsync();
        var chat = await NewChatAsync();
        await SetSecretAsync(chat, "DEMO_KEY", "header-secret-123");
        var call = await InstallAsync(chat, new()
        {
            ["name"] = "Keyed",
            ["url"] = server.Url,
            ["headers"] = new Dictionary<string, string> { ["Authorization"] = "Bearer DEMO_KEY" },
        });

        Assert.Equal("done", call.Prop("status").Str());
        Assert.Contains("Bearer header-secret-123", server.Authorizations);
        var messages = await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/threads/{chat.ThreadId}/messages");
        Assert.DoesNotContain("header-secret-123", messages.ToString(), StringComparison.Ordinal);
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var approval = await db.Approvals.SingleAsync(a => a.ToolName == "install_mcp_server" && db.Runs.Any(r => r.Id == a.RunId && r.ThreadId == chat.ThreadId));
        Assert.DoesNotContain("header-secret-123", approval.Arguments.ToString(Formatting.None), StringComparison.Ordinal);
        Assert.Contains("DEMO_KEY", approval.Arguments.ToString(Formatting.None), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_secret_gives_the_settings_path()
    {
        await using var server = await McpTestServer.StartAsync();
        var chat = await NewChatAsync();
        var call = await InstallAsync(chat, new()
        {
            ["name"] = "Keyed",
            ["url"] = server.Url,
            ["headers"] = new Dictionary<string, string> { ["X-Key"] = "MISSING_KEY" },
        });

        Assert.Equal("error", call.Prop("status").Str());
        Assert.Contains($"The bot has no secret with this name. Ask the person to add it in the settings of the bot: /bots/{chat.BotId}. Do not ask for the value in the chat.", call.Prop("result").Str(), StringComparison.Ordinal);
        Assert.DoesNotContain("MISSING_KEY", call.Prop("result").Str(), StringComparison.Ordinal);
        Assert.Empty((await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/integrations")).Items());
    }

    [Fact]
    public async Task A_key_like_secret_name_is_not_repeated_in_the_result()
    {
        await using var server = await McpTestServer.StartAsync();
        var chat = await NewChatAsync();
        var call = await InstallAsync(chat, new()
        {
            ["name"] = "Keyed",
            ["url"] = server.Url,
            ["headers"] = new Dictionary<string, string> { ["X-Key"] = "AKIAIOSFODNN7EXAMPLE" },
        });

        Assert.Equal("error", call.Prop("status").Str());
        Assert.Contains($"The bot has no secret with this name. Ask the person to add it in the settings of the bot: /bots/{chat.BotId}. Do not ask for the value in the chat.", call.Prop("result").Str(), StringComparison.Ordinal);
        Assert.DoesNotContain("AKIAIOSFODNN7EXAMPLE", call.Prop("result").Str(), StringComparison.Ordinal);
        Assert.Empty((await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/integrations")).Items());
    }

    [Fact]
    public async Task A_header_with_three_parts_is_refused()
    {
        await using var server = await McpTestServer.StartAsync();
        var chat = await NewChatAsync();
        await SetSecretAsync(chat, "DEMO_KEY", "header-secret-123");
        var call = await InstallAsync(chat, new()
        {
            ["name"] = "Keyed",
            ["url"] = server.Url,
            ["headers"] = new Dictionary<string, string> { ["Authorization"] = "Bearer extra DEMO_KEY" },
        });

        Assert.Equal("error", call.Prop("status").Str());
        Assert.Contains("Give the name of a secret, not its value.", call.Prop("result").Str(), StringComparison.Ordinal);
        Assert.DoesNotContain("header-secret-123", call.Prop("result").Str(), StringComparison.Ordinal);
        Assert.Empty((await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/integrations")).Items());
    }

    [Fact]
    public async Task A_header_with_a_prefix_that_has_a_digit_is_refused()
    {
        await using var server = await McpTestServer.StartAsync();
        var chat = await NewChatAsync();
        await SetSecretAsync(chat, "DEMO_KEY", "header-secret-123");
        var call = await InstallAsync(chat, new()
        {
            ["name"] = "Keyed",
            ["url"] = server.Url,
            ["headers"] = new Dictionary<string, string> { ["Authorization"] = "Bearer1 DEMO_KEY" },
        });

        Assert.Equal("error", call.Prop("status").Str());
        Assert.Contains("Give the name of a secret, not its value.", call.Prop("result").Str(), StringComparison.Ordinal);
        Assert.Empty((await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/integrations")).Items());
    }

    [Fact]
    public async Task A_value_in_place_of_a_secret_name_is_not_repeated_in_the_result()
    {
        await using var server = await McpTestServer.StartAsync();
        var chat = await NewChatAsync();
        var call = await InstallAsync(chat, new()
        {
            ["name"] = "Keyed",
            ["url"] = server.Url,
            ["headers"] = new Dictionary<string, string> { ["Authorization"] = "Bearer ghp_real_token_value" },
        });

        Assert.Equal("error", call.Prop("status").Str());
        Assert.Contains("Give the name of a secret, not its value.", call.Prop("result").Str(), StringComparison.Ordinal);
        Assert.DoesNotContain("ghp_real_token_value", call.Prop("result").Str(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_member_who_is_no_admin_is_refused()
    {
        var (owner, _, _) = await TestAccounts.SignUpAsync(api);
        var (member, memberEmail, memberId) = await TestAccounts.SignUpAsync(api);
        var space = await (await owner.PostJsonAsync("/api/spaces", new { name = "Team" })).Content.ReadTokenAsync();
        var spaceId = space.Prop("id").Str()!;
        var invited = await owner.PostJsonAsync($"/api/spaces/{spaceId}/members", new { email = memberEmail, role = "member" });
        Assert.Equal(HttpStatusCode.Created, invited.StatusCode);
        var bot = await owner.PostJsonAsync($"/api/spaces/{spaceId}/bots", new { name = "Helper", instructions = "Be brief.", color = "blue" });
        var botId = (await bot.Content.ReadTokenAsync()).Prop("id").Str()!;

        await using var scope = api.Services.CreateAsyncScope();
        var tool = scope.ServiceProvider.GetServices<ITool>().Single(t => t.Definition.Name == "install_mcp_server");
        var context = new ToolContext(scope.ServiceProvider, Guid.Parse(spaceId), Guid.Parse(botId), Guid.NewGuid(), Guid.Parse(memberId));
        var refusal = await Assert.ThrowsAsync<ToolInputException>(() => tool.RunAsync(new JObject { ["name"] = "Demo", ["url"] = "http://127.0.0.1:1/mcp" }, context, CancellationToken.None));

        Assert.Equal("Only an admin of the space can add an MCP server.", refusal.Message);
    }

    [Fact]
    public async Task A_needs_auth_server_gives_the_page_path_and_stays_attached()
    {
        await using var server = await McpTestServer.StartAsync(requireOAuth: true);
        var chat = await NewChatAsync();
        var call = await InstallAsync(chat, new() { ["name"] = "Secure", ["url"] = server.Url });

        Assert.Equal("done", call.Prop("status").Str());
        var integration = (await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/integrations")).Items().Single();
        var id = integration.Prop("id").Str()!;
        Assert.Contains("Installed: Secure. It needs a sign-in.", call.Prop("result").Str(), StringComparison.Ordinal);
        Assert.Contains($"Open /integrations/{id} to allow the access.", call.Prop("result").Str(), StringComparison.Ordinal);
        Assert.True(call.Prop("result").Str()!.IndexOf("Installed: Secure. It needs a sign-in.", StringComparison.Ordinal) < call.Prop("result").Str()!.IndexOf($"Open /integrations/{id}", StringComparison.Ordinal));
        Assert.DoesNotContain(server.Url, call.Prop("result").Str(), StringComparison.Ordinal);
        Assert.Equal([chat.BotId], integration.Prop("botIds").Items().Select(i => i.Str()));
    }

    [Fact]
    public async Task An_http_address_is_refused_when_private_networks_are_off()
    {
        var chat = await NewChatAsync();
        var web = api.Services.GetRequiredService<Autobots.Agent.Tools.WebToolOptions>();
        var before = web.AllowPrivateNetworks;
        web.AllowPrivateNetworks = false;
        try
        {
            await using var scope = api.Services.CreateAsyncScope();
            var tool = scope.ServiceProvider.GetServices<ITool>().Single(t => t.Definition.Name == "install_mcp_server");
            var context = new ToolContext(scope.ServiceProvider, Guid.Parse(chat.SpaceId), Guid.Parse(chat.BotId), chat.ThreadId, chat.AccountId);
            var refusal = await Assert.ThrowsAsync<ToolInputException>(() => tool.RunAsync(new JObject { ["name"] = "Http Server", ["url"] = "http://127.0.0.1:12345/mcp" }, context, CancellationToken.None));
            Assert.Contains("https", refusal.Message, StringComparison.Ordinal);
        }
        finally
        {
            web.AllowPrivateNetworks = before;
        }
    }

    [Fact]
    public async Task A_command_for_a_bot_without_a_computer_gives_the_attach_error()
    {
        var chat = await NewChatAsync(usesComputer: false);
        await using var scope = api.Services.CreateAsyncScope();
        var tool = scope.ServiceProvider.GetServices<ITool>().Single(t => t.Definition.Name == "install_mcp_server");
        var context = new ToolContext(scope.ServiceProvider, Guid.Parse(chat.SpaceId), Guid.Parse(chat.BotId), chat.ThreadId, chat.AccountId);
        var refusal = await Assert.ThrowsAsync<ToolInputException>(() => tool.RunAsync(new JObject { ["name"] = "Local", ["command"] = "python3" }, context, CancellationToken.None));

        Assert.Equal("This server runs on the computer of the bot. Turn on the computer of the bot first.", refusal.Message);
    }

    [Fact]
    public async Task A_library_server_is_attached()
    {
        await using var server = await McpTestServer.StartAsync();
        var chat = await NewChatAsync();
        var created = await chat.Client.PostJsonAsync($"/api/spaces/{chat.SpaceId}/integrations", new { name = "Library Server", transport = "http", url = server.Url });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var call = await InstallAsync(chat, new() { ["library_name"] = "Library Server" });

        Assert.Equal("done", call.Prop("status").Str());
        Assert.Equal("Attached: Library Server.", call.Prop("result").Str());
        Assert.DoesNotContain("ready now", call.Prop("result").Str(), StringComparison.Ordinal);
        var integrations = (await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/integrations")).Items().ToList();
        Assert.Single(integrations);
        Assert.Equal([chat.BotId], integrations[0].Prop("botIds").Items().Select(i => i.Str()));
    }

    [Fact]
    public async Task A_library_server_with_openapi_does_not_name_the_coding_clis()
    {
        var chat = await NewChatAsync(usesComputer: true);
        var created = await chat.Client.PostJsonAsync($"/api/spaces/{chat.SpaceId}/integrations", new { name = "Api Library Server", transport = "openapi", url = "https://example.com/openapi.json" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var call = await InstallAsync(chat, new() { ["library_name"] = "Api Library Server" });

        Assert.Equal("done", call.Prop("status").Str());
        Assert.Equal("Attached: Api Library Server.", call.Prop("result").Str());
        Assert.DoesNotContain("coding CLIs", call.Prop("result").Str(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_empty_command_beside_a_catalog_id_uses_the_catalog_command()
    {
        var chat = await NewChatAsync(usesComputer: true);
        var catalog = (await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/integrations/catalog")).Items().ToList();
        var entry = catalog.FirstOrDefault(c => c.Prop("transport").Str() == "stdio");
        Assert.SkipUnless(entry is not null, "No catalog row has the stdio transport.");
        SetBridgeEcho("echo: hello");

        var call = await InstallAsync(chat, new()
        {
            ["catalog_id"] = entry!.Prop("id").Str(),
            ["command"] = "",
            ["name"] = "",
        });

        Assert.Equal("done", call.Prop("status").Str());
        var integration = (await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/integrations")).Items().Single();
        Assert.Equal("computer", integration.Prop("transport").Str());
        Assert.NotNull(integration.Prop("command").Str());
        Assert.NotEmpty(integration.Prop("command").Str()!);
        Assert.Contains("list", api.Sandbox.McpCommands);
    }

    [Fact]
    public async Task A_catalog_row_with_stdio_becomes_computer()
    {
        var chat = await NewChatAsync(usesComputer: true);
        var catalog = (await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/integrations/catalog")).Items().ToList();
        var entry = catalog.FirstOrDefault(c => c.Prop("transport").Str() == "stdio");
        Assert.SkipUnless(entry is not null, "No catalog row has the stdio transport.");
        SetBridgeEcho("echo: hello");

        var call = await InstallAsync(chat, new() { ["catalog_id"] = entry!.Prop("id").Str() });

        Assert.Equal("done", call.Prop("status").Str());
        Assert.Contains("ready now", call.Prop("result").Str(), StringComparison.Ordinal);
        var integration = (await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/integrations")).Items().Single();
        Assert.Equal("computer", integration.Prop("transport").Str());
        Assert.NotNull(integration.Prop("command").Str());
        Assert.Contains("list", api.Sandbox.McpCommands);
    }
}
