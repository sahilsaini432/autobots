using System.Net;
using System.Text.Json.Nodes;
using Autobots.Agent;
using Autobots.Agent.Integrations;
using Autobots.Serialization;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Autobots.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Authentication;
using Newtonsoft.Json.Linq;

namespace Autobots.Api.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public sealed class ComputerServerTests(ApiFixture api)
{
    private sealed record Chat(HttpClient Client, string SpaceId, string BotId, Guid ThreadId);

    private async Task<Chat> NewChatAsync()
    {
        api.Sandbox.Reset();
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = (await client.GetTokenAsync("/api/spaces")).Items().First().Prop("id").Str()!;
        var bot = await client.PostJsonAsync($"/api/spaces/{spaceId}/bots", new { name = "Helper Bot", instructions = "Be brief.", color = "blue", usesComputer = true });
        var botId = (await bot.Content.ReadTokenAsync()).Prop("id").Str()!;
        var thread = await client.PostJsonAsync($"/api/spaces/{spaceId}/threads", new { botId });
        return new Chat(client, spaceId, botId, Guid.Parse((await thread.Content.ReadTokenAsync()).Prop("id").Str()!));
    }

    private static async Task<Chat> NewBotAsync(Chat first)
    {
        var bot = await first.Client.PostJsonAsync($"/api/spaces/{first.SpaceId}/bots", new { name = "Second Bot", instructions = "Be brief.", color = "green", usesComputer = true });
        var botId = (await bot.Content.ReadTokenAsync()).Prop("id").Str()!;
        var thread = await first.Client.PostJsonAsync($"/api/spaces/{first.SpaceId}/threads", new { botId });
        return new Chat(first.Client, first.SpaceId, botId, Guid.Parse((await thread.Content.ReadTokenAsync()).Prop("id").Str()!));
    }

    private async Task SendAndWaitAsync(Chat chat, string text)
    {
        var response = await chat.Client.PostJsonAsync($"/api/spaces/{chat.SpaceId}/threads/{chat.ThreadId}/messages", new { text });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        await api.Services.GetRequiredService<RunHost>().WhenIdleAsync();
    }

    private async Task RunShellAsync(Chat chat, string command = "echo hi", string text = "Run it.")
    {
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index == 0
            ? FakeModel.ToolCall("shell", new() { ["command"] = command })
            : FakeModel.Text("Ok.");
        await SendAndWaitAsync(chat, text);
        Assert.Equal("done", (await CallsAsync(chat)).Last().Prop("status").Str());
    }

    private static async Task<List<JToken>> CallsAsync(Chat chat) =>
        [.. (await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/threads/{chat.ThreadId}/messages"))
            .Items().SelectMany(m => m.Prop("blocks").Items()).Where(b => b.Prop("type").Str() == "tool_call")];

    private static async Task<string> AddHttpAsync(Chat chat, string name, string url, object? headers = null, string? oauthClientId = null)
    {
        var response = await chat.Client.PostJsonAsync($"/api/spaces/{chat.SpaceId}/integrations",
            new { name, transport = "http", url, headers, oauthClientId });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadTokenAsync()).Prop("id").Str()!;
    }

    private static async Task AttachAsync(Chat chat, string integrationId)
    {
        var response = await chat.Client.PutAsync($"/api/spaces/{chat.SpaceId}/bots/{chat.BotId}/integrations/{integrationId}", null);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static async Task<string> AddSkillAsync(Chat chat, string name)
    {
        var response = await chat.Client.PostJsonAsync($"/api/spaces/{chat.SpaceId}/skills",
            new { name, description = "", instructions = "Make the report." });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadTokenAsync()).Prop("id").Str()!;
    }

    private static async Task AttachSkillAsync(Chat chat, string skillId)
    {
        var response = await chat.Client.PutJsonAsync($"/api/spaces/{chat.SpaceId}/bots/{chat.BotId}/skills/{skillId}", null);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static async Task<string> AddComputerServerAsync(Chat chat, string name, string command, List<string> args, Dictionary<string, string> env)
    {
        var response = await chat.Client.PostJsonAsync($"/api/spaces/{chat.SpaceId}/integrations",
            new { name, transport = "computer", command, args, env });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadTokenAsync()).Prop("id").Str()!;
    }

    private static async Task<JToken> TestAsync(Chat chat, string integrationId)
    {
        var response = await chat.Client.PostAsync($"/api/spaces/{chat.SpaceId}/integrations/{integrationId}/test", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadTokenAsync();
    }

    private void SetBridgeEcho(string answer, bool isError = false)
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
            ["isError"] = isError,
        };
    }

    private async Task SetSavedToolsAsync(string integrationId)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var row = await db.Integrations.FirstAsync(i => i.Id == Guid.Parse(integrationId));
        row.Tools = JArray.Parse("""[{"name":"echo","description":"Echoes text.","inputSchema":{"type":"object","properties":{"text":{"type":"string"}}}}]""");
        await db.SaveChangesAsync();
    }

    private async Task RunEchoAsync(Chat chat)
    {
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index == 0
            ? FakeModel.ToolCall("Local_Helper__echo", new() { ["text"] = "hello" })
            : FakeModel.Text("Ok.");
        await SendAndWaitAsync(chat, "Echo hello.");
    }

    private async Task RunTextAsync(Chat chat)
    {
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = _ => FakeModel.Text("Ok.");
        await SendAndWaitAsync(chat, "Say ok.");
    }

    private async Task ShareComputerAsync(Chat first, Chat second)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var computerId = await db.Bots.AsNoTracking().Where(b => b.Id == Guid.Parse(first.BotId)).Select(b => b.ComputerId).FirstAsync();
        await db.Bots.Where(b => b.Id == Guid.Parse(second.BotId)).ExecuteUpdateAsync(s => s.SetProperty(b => b.ComputerId, computerId));
    }

    private int PythonCommands() => api.Sandbox.Commands.Count(c => c[0] == "python3");

    [Fact]
    public async Task A_server_name_with_a_dash_reaches_the_computer_with_a_variable_name_and_no_secret()
    {
        var chat = await NewChatAsync();
        var id = await AddHttpAsync(chat, "My-Server", "https://example.com/mcp", new Dictionary<string, string> { ["X-Api-Key"] = "super-secret-key-123" });
        await AttachAsync(chat, id);

        await RunShellAsync(chat);

        var server = api.Sandbox.SetupServers["my-server"];
        Assert.Contains("\"type\":\"http\"", server, StringComparison.Ordinal);
        Assert.Contains("\"url\":\"https://example.com/mcp\"", server, StringComparison.Ordinal);
        Assert.Contains("\"X-Api-Key\":\"AUTOBOTS_MCP_MY_SERVER_X_API_KEY\"", server, StringComparison.Ordinal);
        Assert.DoesNotContain("super-secret-key-123", string.Join('\n', api.Sandbox.Commands.Select(c => string.Join(' ', c))), StringComparison.Ordinal);
        Assert.DoesNotContain("super-secret-key-123", string.Join('\n', api.Sandbox.SetupPackages.Values), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_shell_gets_the_variable_and_the_output_hides_the_value_and_the_bearer_token()
    {
        var chat = await NewChatAsync();
        var id = await AddHttpAsync(chat, "Keyed", "https://example.com/mcp", new Dictionary<string, string>
        {
            ["Authorization"] = "Bearer secret-token-123",
            ["X-Key"] = "plain-secret-456",
        });
        await AttachAsync(chat, id);

        await RunShellAsync(chat, "echo ${AUTOBOTS_MCP_KEYED_AUTHORIZATION#Bearer } $AUTOBOTS_MCP_KEYED_X_KEY");

        Assert.Equal("Bearer secret-token-123", api.Sandbox.LastEnvironment["AUTOBOTS_MCP_KEYED_AUTHORIZATION"]);
        Assert.Equal("plain-secret-456", api.Sandbox.LastEnvironment["AUTOBOTS_MCP_KEYED_X_KEY"]);
        var result = (await CallsAsync(chat)).Single().Prop("result").Str()!;
        Assert.Contains("[redacted]", result, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-token-123", result, StringComparison.Ordinal);
        Assert.DoesNotContain("plain-secret-456", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_second_bot_on_the_same_computer_without_the_server_gets_no_variable()
    {
        var chat = await NewChatAsync();
        var id = await AddHttpAsync(chat, "Keyed", "https://example.com/mcp", new Dictionary<string, string> { ["X-Key"] = "plain-secret-456" });
        await AttachAsync(chat, id);
        await RunShellAsync(chat);
        Assert.Contains("AUTOBOTS_MCP_KEYED_X_KEY", api.Sandbox.SetupServers["keyed"], StringComparison.Ordinal);

        var second = await NewBotAsync(chat);
        await ShareComputerAsync(chat, second);
        await RunShellAsync(second, "echo $AUTOBOTS_MCP_KEYED_X_KEY");

        Assert.False(api.Sandbox.LastEnvironment.ContainsKey("AUTOBOTS_MCP_KEYED_X_KEY"));
    }

    [Fact]
    public async Task A_server_with_an_oauth_state_and_no_token_is_left_out()
    {
        await using var server = await McpTestServer.StartAsync(requireOAuth: true);
        var chat = await NewChatAsync();
        var id = await AddHttpAsync(chat, "Secure", server.Url, oauthClientId: "client-1");
        await AttachAsync(chat, id);

        await RunShellAsync(chat);

        Assert.Empty(api.Sandbox.SetupServers);
        Assert.Equal(0, PythonCommands());
    }

    [Fact]
    public async Task A_computer_server_reaches_the_computer_as_stdio_with_its_command_args_and_variable_names()
    {
        var chat = await NewChatAsync();
        var id = await AddComputerServerAsync(chat, "Local Helper", "python3", ["-m", "helper"],
            new Dictionary<string, string> { ["API_KEY"] = "env-secret-789", ["X-Token"] = "env-token-012" });
        await AttachAsync(chat, id);

        await RunShellAsync(chat);

        var server = api.Sandbox.SetupServers["local-helper"];
        Assert.Contains("\"type\":\"stdio\"", server, StringComparison.Ordinal);
        Assert.Contains("\"command\":\"python3\"", server, StringComparison.Ordinal);
        Assert.Contains("\"args\":[\"-m\",\"helper\"]", server, StringComparison.Ordinal);
        Assert.Contains("\"API_KEY\":\"AUTOBOTS_MCP_LOCAL_HELPER_API_KEY\"", server, StringComparison.Ordinal);
        Assert.Contains("\"X-Token\":\"AUTOBOTS_MCP_LOCAL_HELPER_X_TOKEN\"", server, StringComparison.Ordinal);
        Assert.Equal("env-secret-789", api.Sandbox.LastEnvironment["AUTOBOTS_MCP_LOCAL_HELPER_API_KEY"]);
    }

    [Fact]
    public async Task Two_servers_that_would_share_a_variable_name_get_different_names()
    {
        var chat = await NewChatAsync();
        var first = await AddHttpAsync(chat, "A", "https://example.com/mcp", new Dictionary<string, string> { ["b_c"] = "value-one" });
        var second = await AddHttpAsync(chat, "A B", "https://example.com/mcp", new Dictionary<string, string> { ["c"] = "value-two" });
        await AttachAsync(chat, first);
        await AttachAsync(chat, second);

        await RunShellAsync(chat);

        Assert.Contains("\"b_c\":\"AUTOBOTS_MCP_A_B_C\"", api.Sandbox.SetupServers["a"], StringComparison.Ordinal);
        Assert.Contains("\"c\":\"AUTOBOTS_MCP_A_B_C_2\"", api.Sandbox.SetupServers["a-b"], StringComparison.Ordinal);
        Assert.Equal("value-one", api.Sandbox.LastEnvironment["AUTOBOTS_MCP_A_B_C"]);
        Assert.Equal("value-two", api.Sandbox.LastEnvironment["AUTOBOTS_MCP_A_B_C_2"]);
    }

    [Fact]
    public async Task A_skill_conflict_and_a_server_conflict_use_the_second_name_and_the_next_call_sends_no_setup()
    {
        var chat = await NewChatAsync();
        var skillId = await AddSkillAsync(chat, "PDF Report");
        await AttachSkillAsync(chat, skillId);
        var serverId = await AddHttpAsync(chat, "My Server", "https://example.com/mcp", new Dictionary<string, string> { ["X-Key"] = "key-123" });
        await AttachAsync(chat, serverId);
        api.Sandbox.SetupConflictOnce.Add("pdf-report");
        api.Sandbox.SetupConflictOnce.Add("my-server");

        await RunShellAsync(chat);

        Assert.Equal(skillId, api.Sandbox.SetupSkills["pdf-report-2"]);
        Assert.True(api.Sandbox.SetupServers.ContainsKey("my-server-2"));
        Assert.False(api.Sandbox.SetupSkills.ContainsKey("pdf-report"));
        Assert.False(api.Sandbox.SetupServers.ContainsKey("my-server"));

        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index == 0
            ? FakeModel.ToolCall("load_skill", new() { ["name"] = "PDF Report" })
            : FakeModel.Text("Ok.");
        await SendAndWaitAsync(chat, "Load the skill.");
        var result = (await CallsAsync(chat)).Last().Prop("result").Str()!;
        Assert.Contains("The files are in ~/.agents/skills/pdf-report-2 on your computer.", result, StringComparison.Ordinal);

        var commands = PythonCommands();
        await RunShellAsync(chat, "echo hi", "Second.");

        Assert.Equal(commands, PythonCommands());
    }

    [Fact]
    public async Task A_detached_server_is_gone_at_the_next_use()
    {
        var chat = await NewChatAsync();
        var id = await AddHttpAsync(chat, "Keyed", "https://example.com/mcp", new Dictionary<string, string> { ["X-Key"] = "plain-secret-456" });
        await AttachAsync(chat, id);
        await RunShellAsync(chat);
        Assert.True(api.Sandbox.SetupServers.ContainsKey("keyed"));

        var response = await chat.Client.DeleteAsync($"/api/spaces/{chat.SpaceId}/bots/{chat.BotId}/integrations/{id}");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        await RunShellAsync(chat, "echo hi", "Second.");

        Assert.Empty(api.Sandbox.SetupServers);
    }

    [Fact]
    public async Task An_expired_oauth_token_is_refreshed_before_the_shell_command()
    {
        await using var server = await McpTestServer.StartAsync(requireOAuth: true);
        var chat = await NewChatAsync();
        var id = await AddHttpAsync(chat, "Secure", server.Url);
        await AttachAsync(chat, id);

        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
            var protector = scope.ServiceProvider.GetRequiredService<SecretProtector>();
            var row = await db.Integrations.SingleAsync(i => i.Id == Guid.Parse(id));
            var config = McpServerConfig.Read(row, protector);
            config.OAuth ??= new McpOAuthState { ClientId = "client-1" };
            config.OAuth.Token = JObject.FromObject(new TokenContainer
            {
                AccessToken = McpTestServer.Token,
                TokenType = "Bearer",
                RefreshToken = "refresh-1",
                ExpiresIn = 3600,
                ObtainedAt = DateTimeOffset.UtcNow.AddHours(-1).AddSeconds(-1),
            });
            config.Write(row, protector);
            await db.SaveChangesAsync();
        }

        await RunShellAsync(chat, "echo ${AUTOBOTS_MCP_SECURE_AUTHORIZATION#Bearer }");

        Assert.Contains("refresh_token", server.TokenRequests);
        Assert.Contains($"Bearer {McpTestServer.RefreshedToken}", server.Authorizations);
        Assert.Equal($"Bearer {McpTestServer.RefreshedToken}", api.Sandbox.LastEnvironment["AUTOBOTS_MCP_SECURE_AUTHORIZATION"]);
        var result = (await CallsAsync(chat)).Single().Prop("result").Str()!;
        Assert.Contains("[redacted]", result, StringComparison.Ordinal);
        Assert.DoesNotContain(McpTestServer.RefreshedToken, result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_computer_server_lists_its_tools_once_saves_them_and_the_model_calls_a_tool()
    {
        var chat = await NewChatAsync();
        var id = await AddComputerServerAsync(chat, "Local Helper", "python3", ["-m", "helper"], new Dictionary<string, string> { ["API_KEY"] = "env-secret-789" });
        await AttachAsync(chat, id);
        SetBridgeEcho("echo: hello");

        await RunEchoAsync(chat);

        var call = (await CallsAsync(chat)).Single();
        Assert.Equal("Local_Helper__echo", call.Prop("name").Str());
        Assert.Equal("done", call.Prop("status").Str());
        Assert.Equal("echo: hello", call.Prop("result").Str());
        Assert.Equal(["list", "call"], api.Sandbox.McpCommands);
        Assert.Equal(120, api.Sandbox.McpRequests[0]["timeout"]!.GetValue<int>());
        Assert.Equal(id, api.Sandbox.McpRequests[0]["id"]!.GetValue<string>());
        Assert.Equal("echo", api.Sandbox.McpRequests[1]["tool"]!.GetValue<string>());
        Assert.Equal("hello", api.Sandbox.McpRequests[1]["arguments"]!["text"]!.GetValue<string>());
        Assert.Equal("env-secret-789", api.Sandbox.McpEnvironments[1]["API_KEY"]);
        Assert.DoesNotContain("env-secret-789", string.Join('\n', api.Sandbox.McpRequests.Select(r => r.ToJsonString())), StringComparison.Ordinal);
        Assert.DoesNotContain("env-secret-789", string.Join('\n', api.Sandbox.Commands.Select(c => string.Join(' ', c))), StringComparison.Ordinal);

        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
            var saved = (await db.Integrations.AsNoTracking().SingleAsync(i => i.Id == Guid.Parse(id))).Tools;
            Assert.NotNull(saved);
            Assert.Equal("echo", (string?)saved![0]!["name"]);
        }

        await RunEchoAsync(chat);

        Assert.Equal(["list", "call", "call"], api.Sandbox.McpCommands);
    }

    [Fact]
    public async Task The_bot_settings_page_lists_a_computer_server_without_starting_a_computer()
    {
        var chat = await NewChatAsync();
        var id = await AddComputerServerAsync(chat, "Local Helper", "python3", ["-m", "helper"], new Dictionary<string, string> { ["API_KEY"] = "env-secret-789" });
        await AttachAsync(chat, id);
        SetBridgeEcho("echo: hello");

        var missing = await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/bots/{chat.BotId}/tools");
        Assert.DoesNotContain(missing.Items(), t => t.Prop("name").Str() == "Local_Helper__echo");
        Assert.Empty(api.Sandbox.McpCommands);
        Assert.Empty(api.Sandbox.Ensured);

        await SetSavedToolsAsync(id);

        var shown = await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/bots/{chat.BotId}/tools");
        Assert.Contains(shown.Items(), t => t.Prop("name").Str() == "Local_Helper__echo" && t.Prop("available").Bool());
        Assert.Empty(api.Sandbox.McpCommands);
        Assert.Empty(api.Sandbox.Ensured);
    }

    [Fact]
    public async Task A_computer_tool_error_reaches_the_model_and_the_secret_stays_out_of_the_request()
    {
        var chat = await NewChatAsync();
        var id = await AddComputerServerAsync(chat, "Local Helper", "python3", ["-m", "helper"], new Dictionary<string, string> { ["API_KEY"] = "env-secret-789" });
        await AttachAsync(chat, id);
        SetBridgeEcho("bad: env-secret-789", isError: true);

        await RunEchoAsync(chat);

        var call = (await CallsAsync(chat)).Single();
        Assert.Equal("error", call.Prop("status").Str());
        Assert.Contains("[redacted]", call.Prop("result").Str()!, StringComparison.Ordinal);
        Assert.DoesNotContain("env-secret-789", call.Prop("result").Str()!, StringComparison.Ordinal);
        Assert.Equal("env-secret-789", api.Sandbox.McpEnvironments[1]["API_KEY"]);
        Assert.DoesNotContain("env-secret-789", string.Join('\n', api.Sandbox.McpRequests.Select(r => r.ToJsonString())), StringComparison.Ordinal);
        Assert.DoesNotContain("env-secret-789", string.Join('\n', api.Sandbox.Commands.Select(c => string.Join(' ', c))), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_computer_server_that_does_not_start_does_not_stop_the_run_and_is_not_tried_again_at_once()
    {
        var chat = await NewChatAsync();
        var id = await AddComputerServerAsync(chat, "Local Helper", "python3", ["-m", "helper"], new Dictionary<string, string> { ["API_KEY"] = "env-secret-789" });
        await AttachAsync(chat, id);
        SetBridgeEcho("echo: hello");
        api.Sandbox.McpListFails = true;

        await RunTextAsync(chat);

        Assert.Equal(["list"], api.Sandbox.McpCommands);

        await RunTextAsync(chat);

        Assert.Equal(["list"], api.Sandbox.McpCommands);
    }

    [Fact]
    public async Task A_computer_start_that_ends_with_a_cancellation_does_not_stop_the_run()
    {
        var chat = await NewChatAsync();
        var id = await AddComputerServerAsync(chat, "Local Helper", "python3", ["-m", "helper"], new Dictionary<string, string> { ["API_KEY"] = "env-secret-789" });
        await AttachAsync(chat, id);
        SetBridgeEcho("echo: hello");
        api.Sandbox.EnsureRunningCancels = true;

        await RunTextAsync(chat);

        Assert.Empty(api.Sandbox.McpCommands);
        Assert.NotEmpty(api.Model.Calls);
    }

    [Fact]
    public async Task A_bot_without_a_computer_gets_no_tools_of_a_computer_server()
    {
        var chat = await NewChatAsync();
        var id = await AddComputerServerAsync(chat, "Local Helper", "python3", ["-m", "helper"], new Dictionary<string, string> { ["API_KEY"] = "env-secret-789" });
        await AttachAsync(chat, id);
        await chat.Client.PutJsonAsync($"/api/spaces/{chat.SpaceId}/bots/{chat.BotId}", new { name = "Helper Bot", usesComputer = false });
        SetBridgeEcho("echo: hello");

        var tools = await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/bots/{chat.BotId}/tools");

        Assert.DoesNotContain(tools.Items(), t => t.Prop("name").Str() == "Local_Helper__echo");
        Assert.Empty(api.Sandbox.McpCommands);
        Assert.Empty(api.Sandbox.Ensured);
    }

    [Fact]
    public async Task A_computer_server_creates_without_allow_stdio()
    {
        var chat = await NewChatAsync();
        var options = api.Services.GetRequiredService<McpOptions>();
        var before = options.AllowStdio;
        options.AllowStdio = false;
        try
        {
            var response = await chat.Client.PostJsonAsync($"/api/spaces/{chat.SpaceId}/integrations",
                new { name = "Local Helper", transport = "computer", command = "python3", args = new List<string> { "-m", "helper" }, env = new Dictionary<string, string> { ["API_KEY"] = "env-secret-789" } });

            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var created = await response.Content.ReadTokenAsync();
            Assert.Equal("computer", created.Prop("transport").Str());
            Assert.Equal("python3", created.Prop("command").Str());
            Assert.DoesNotContain("env-secret-789", created.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("\"helper\"", created.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            options.AllowStdio = before;
        }
    }

    [Fact]
    public async Task A_member_gets_forbidden_for_a_computer_server()
    {
        var (owner, _, _) = await TestAccounts.SignUpAsync(api);
        var (member, memberEmail, _) = await TestAccounts.SignUpAsync(api);
        var space = await (await owner.PostJsonAsync("/api/spaces", new { name = "Team" })).Content.ReadTokenAsync();
        var spaceId = space.Prop("id").Str()!;
        var invited = await owner.PostJsonAsync($"/api/spaces/{spaceId}/members", new { email = memberEmail, role = "member" });
        Assert.Equal(HttpStatusCode.Created, invited.StatusCode);

        var response = await member.PostJsonAsync($"/api/spaces/{spaceId}/integrations",
            new { name = "Local Helper", transport = "computer", command = "python3", args = new List<string> { "-m", "helper" } });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task An_attach_to_a_bot_without_a_computer_is_a_bad_request()
    {
        var chat = await NewChatAsync();
        await chat.Client.PutJsonAsync($"/api/spaces/{chat.SpaceId}/bots/{chat.BotId}", new { name = "Helper Bot", usesComputer = false });
        var id = await AddComputerServerAsync(chat, "Local Helper", "python3", ["-m", "helper"], new Dictionary<string, string> { ["API_KEY"] = "env-secret-789" });

        var response = await chat.Client.PutAsync($"/api/spaces/{chat.SpaceId}/bots/{chat.BotId}/integrations/{id}", null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("This server runs on the computer of the bot. Turn on the computer of the bot first.", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_attach_and_a_detach_reach_a_running_computer_without_a_tool_call()
    {
        var chat = await NewChatAsync();
        await RunShellAsync(chat);
        Assert.Empty(api.Sandbox.SetupServers);
        var ensured = api.Sandbox.Ensured.Count;
        var id = await AddComputerServerAsync(chat, "Local Helper", "python3", ["-m", "helper"], new Dictionary<string, string> { ["API_KEY"] = "env-secret-789" });

        await AttachAsync(chat, id);

        Assert.True(api.Sandbox.SetupServers.ContainsKey("local-helper"));
        Assert.Equal(ensured, api.Sandbox.Ensured.Count);
        Assert.Empty(api.Sandbox.McpCommands);

        var response = await chat.Client.DeleteAsync($"/api/spaces/{chat.SpaceId}/bots/{chat.BotId}/integrations/{id}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(api.Sandbox.SetupServers);
        Assert.Equal(ensured, api.Sandbox.Ensured.Count);
        Assert.Empty(api.Sandbox.McpCommands);
    }

    [Fact]
    public async Task A_test_of_a_computer_server_gives_the_tool_names()
    {
        var chat = await NewChatAsync();
        var id = await AddComputerServerAsync(chat, "Local Helper", "python3", ["-m", "helper"], new Dictionary<string, string> { ["API_KEY"] = "env-secret-789" });
        await AttachAsync(chat, id);
        SetBridgeEcho("echo: hello");

        var test = await TestAsync(chat, id);

        Assert.Equal("ok", test.Prop("status").Str());
        Assert.Equal(["echo"], test.Prop("tools").Items().Select(t => t.Str()));
        Assert.Equal(["list"], api.Sandbox.McpCommands);
    }

    [Fact]
    public async Task A_test_without_an_attached_bot_gives_the_error_text()
    {
        var chat = await NewChatAsync();
        var id = await AddComputerServerAsync(chat, "Local Helper", "python3", ["-m", "helper"], new Dictionary<string, string> { ["API_KEY"] = "env-secret-789" });

        var test = await TestAsync(chat, id);

        Assert.Equal("error", test.Prop("status").Str());
        Assert.Equal("Give this server to a bot that has a computer first.", test.Prop("error").Str());
        Assert.Empty(test.Prop("tools").Items());
    }
}
