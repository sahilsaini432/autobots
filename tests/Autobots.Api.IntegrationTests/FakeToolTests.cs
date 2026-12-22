using System.Net;
using System.Net.Http.Headers;
using Autobots.Agent;
using Autobots.Agent.Computers;
using Autobots.Agent.Tools;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Autobots.Serialization;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;

namespace Autobots.Api.IntegrationTests;

/// <summary>Shared state for the fake tools of one test.</summary>
internal sealed class FakeToolState
{
    public bool Installed { get; set; }
    public int AskRuns { get; set; }
    public int PlainRuns { get; set; }
}

internal sealed class FakeAskFirstTool(FakeToolState state) : ITool
{
    public ToolDefinition Definition => new("fake_ask", "A fake tool that asks first.", """{"type":"object"}""");

    public bool IsAvailable => true;

    public bool AsksFirst => true;

    public Task<ToolOutput> RunAsync(JObject arguments, ToolContext context, CancellationToken cancellationToken)
    {
        state.AskRuns++;
        return Task.FromResult<ToolOutput>("asked tool ran.");
    }
}

internal sealed class FakePlainTool(FakeToolState state) : ITool
{
    public ToolDefinition Definition => new("fake_plain", "A fake plain tool.", """{"type":"object"}""");

    public bool IsAvailable => true;

    public Task<ToolOutput> RunAsync(JObject arguments, ToolContext context, CancellationToken cancellationToken)
    {
        state.PlainRuns++;
        return Task.FromResult<ToolOutput>("plain tool ran.");
    }
}

internal sealed class FakeSlowTool : ITool
{
    public ToolDefinition Definition => new("fake_slow", "A fake slow tool.", """{"type":"object"}""");

    public bool IsAvailable => true;

    public TimeSpan? Timeout => TimeSpan.FromMilliseconds(200);

    public async Task<ToolOutput> RunAsync(JObject arguments, ToolContext context, CancellationToken cancellationToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
        return "slow tool ran.";
    }
}

internal sealed class FakeInstallTool(FakeToolState state) : ITool
{
    public ToolDefinition Definition => new("fake_install", "A fake tool that installs a new tool.", """{"type":"object"}""");

    public bool IsAvailable => true;

    public Task<ToolOutput> RunAsync(JObject arguments, ToolContext context, CancellationToken cancellationToken)
    {
        state.Installed = true;
        return Task.FromResult(new ToolOutput("Installed.", ToolsChanged: true));
    }
}

internal sealed class FakeNewTool(FakeToolState state) : ITool
{
    public ToolDefinition Definition => new("fake_new", "A fake tool that an install adds.", """{"type":"object"}""");

    public bool IsAvailable => state.Installed;

    public Task<ToolOutput> RunAsync(JObject arguments, ToolContext context, CancellationToken cancellationToken) =>
        Task.FromResult<ToolOutput>("new tool ran.");
}

[Collection(ApiTestGroup.Name)]
public sealed class FakeToolTests(ApiFixture api)
{
    private sealed record Chat(HttpClient Client, string SpaceId, string BotId, Guid ThreadId, IServiceProvider Services, FakeToolState State, Guid AccountId);

    private async Task<Chat> NewChatAsync()
    {
        var state = new FakeToolState();
        var factory = api.Instance.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton(state);
            services.AddSingleton<ITool, FakeAskFirstTool>();
            services.AddSingleton<ITool, FakePlainTool>();
            services.AddSingleton<ITool, FakeSlowTool>();
            services.AddSingleton<ITool, FakeInstallTool>();
            services.AddSingleton<ITool, FakeNewTool>();
        }));
        var client = factory.CreateClient();
        var anonymous = factory.CreateClient();
        var email = TestAccounts.NewEmail();
        var created = await anonymous.PostJsonAsync("/api/auth/sign-up", new { email, password = TestAccounts.Password, name = "Test" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var signIn = await client.PostJsonAsync("/api/auth/sign-in", new { email, password = TestAccounts.Password });
        signIn.EnsureSuccessStatusCode();
        var token = (await signIn.Content.ReadTokenAsync()).Prop("accessToken").Str();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var me = await client.GetTokenAsync("/api/me");
        var spaceId = (await client.GetTokenAsync("/api/spaces")).Items().First().Prop("id").Str()!;
        var bot = await client.PostJsonAsync($"/api/spaces/{spaceId}/bots", new { name = "Helper", instructions = "Be brief.", color = "blue" });
        var botId = (await bot.Content.ReadTokenAsync()).Prop("id").Str()!;
        var thread = await client.PostJsonAsync($"/api/spaces/{spaceId}/threads", new { botId });
        return new Chat(client, spaceId, botId, Guid.Parse((await thread.Content.ReadTokenAsync()).Prop("id").Str()!), factory.Services, state, Guid.Parse(me.Prop("id").Str()!));
    }

    private static async Task SendAndWaitAsync(Chat chat, string text)
    {
        var response = await chat.Client.PostJsonAsync($"/api/spaces/{chat.SpaceId}/threads/{chat.ThreadId}/messages", new { text });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        await chat.Services.GetRequiredService<RunHost>().WhenIdleAsync();
    }

    private static async Task<JToken> MessagesAsync(Chat chat) =>
        await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/threads/{chat.ThreadId}/messages");

    private static async Task<string> RunStatusAsync(Chat chat) =>
        (await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/threads/{chat.ThreadId}/run")).Prop("status").Str()!;

    private static List<JToken> CallsOf(JToken messages) =>
        [.. messages.Items().SelectMany(m => m.Prop("blocks").Items()).Where(b => b.Prop("type").Str() == "tool_call")];

    private static async Task SetAskFirstAsync(Chat chat, string tool, bool askFirst)
    {
        var response = await chat.Client.PutJsonAsync($"/api/spaces/{chat.SpaceId}/bots/{chat.BotId}/tools/{tool}", new { askFirst });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<JToken> ToolsAsync(Chat chat) =>
        await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/bots/{chat.BotId}/tools");

    private static async Task DecideAsync(Chat chat, JToken call, string decision)
    {
        var response = await chat.Client.PostAsync($"/api/spaces/{chat.SpaceId}/approvals/{call.Prop("approvalId").Str()}/{decision}", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await chat.Services.GetRequiredService<RunHost>().WhenIdleAsync();
    }

    private void UseAskTool()
    {
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index == 0
            ? FakeModel.ToolCall("fake_ask", new())
            : FakeModel.Text("Done.");
    }

    [Fact]
    public async Task A_tool_with_AsksFirst_and_no_row_waits_for_a_person()
    {
        var chat = await NewChatAsync();
        UseAskTool();

        await SendAndWaitAsync(chat, "Ask first.");

        Assert.Equal("waiting", await RunStatusAsync(chat));
        Assert.Equal("awaiting", CallsOf(await MessagesAsync(chat)).Single().Prop("status").Str());
        Assert.Equal(0, chat.State.AskRuns);
        await DecideAsync(chat, CallsOf(await MessagesAsync(chat)).Single(), "approve");

        Assert.Equal("done", CallsOf(await MessagesAsync(chat)).Single().Prop("status").Str());
        Assert.Equal(1, chat.State.AskRuns);
        Assert.Equal("completed", await RunStatusAsync(chat));
    }

    [Fact]
    public async Task A_row_with_false_lets_a_tool_with_AsksFirst_run()
    {
        var chat = await NewChatAsync();
        await SetAskFirstAsync(chat, "fake_ask", false);
        UseAskTool();

        await SendAndWaitAsync(chat, "Ask first.");

        Assert.Equal("done", CallsOf(await MessagesAsync(chat)).Single().Prop("status").Str());
        Assert.Equal(1, chat.State.AskRuns);
        Assert.Equal("completed", await RunStatusAsync(chat));
    }

    [Fact]
    public async Task The_settings_api_shows_AsksFirst_without_a_row_and_false_after_a_person_turns_it_off()
    {
        var chat = await NewChatAsync();

        var before = (await ToolsAsync(chat)).Items().Single(t => t.Prop("name").Str() == "fake_ask");
        Assert.True(before.Prop("askFirst").Bool());

        await SetAskFirstAsync(chat, "fake_ask", false);

        var after = (await ToolsAsync(chat)).Items().Single(t => t.Prop("name").Str() == "fake_ask");
        Assert.False(after.Prop("askFirst").Bool());
        var plain = (await ToolsAsync(chat)).Items().Single(t => t.Prop("name").Str() == "fake_plain");
        Assert.False(plain.Prop("askFirst").Bool());
    }

    [Fact]
    public async Task A_messaging_thread_asks_for_a_tool_with_AsksFirst_also_with_a_row_that_has_false()
    {
        var chat = await NewChatAsync();
        await SetAskFirstAsync(chat, "fake_ask", false);
        await using (var scope = chat.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
            var connection = new MessagingConnection
            {
                SpaceId = Guid.Parse(chat.SpaceId),
                BotId = Guid.Parse(chat.BotId),
                AccountId = chat.AccountId,
                Provider = "discord",
                EncryptedCredential = "test",
                ExternalName = "TestBot",
            };
            db.MessagingConnections.Add(connection);
            await db.SaveChangesAsync();
            db.MessagingConversations.Add(new MessagingConversation { ConnectionId = connection.Id, ExternalId = Guid.NewGuid().ToString("N"), ThreadId = chat.ThreadId });
            await db.SaveChangesAsync();
        }

        UseAskTool();
        await SendAndWaitAsync(chat, "Ask first.");

        Assert.Equal("waiting", await RunStatusAsync(chat));
        Assert.Equal("awaiting", CallsOf(await MessagesAsync(chat)).Single().Prop("status").Str());
        Assert.Equal(0, chat.State.AskRuns);
    }

    [Fact]
    public async Task An_approval_model_that_approves_all_does_not_decide_on_a_tool_with_AsksFirst()
    {
        var chat = await NewChatAsync();
        UseAskTool();
        api.Model.ApprovalAnswer = "APPROVE";

        await SendAndWaitAsync(chat, "Ask first.");

        Assert.Equal("waiting", await RunStatusAsync(chat));
        Assert.Equal("awaiting", CallsOf(await MessagesAsync(chat)).Single().Prop("status").Str());
        Assert.Equal(0, chat.State.AskRuns);
        Assert.DoesNotContain(api.Model.Requests, r => r.Role == "approval");
    }

    [Fact]
    public async Task A_tool_that_asks_only_because_of_a_row_still_uses_the_approval_model()
    {
        var chat = await NewChatAsync();
        await SetAskFirstAsync(chat, "fake_plain", true);
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index == 0
            ? FakeModel.ToolCall("fake_plain", new())
            : FakeModel.Text("Done.");
        api.Model.ApprovalAnswer = "APPROVE";

        await SendAndWaitAsync(chat, "Plain.");

        Assert.Equal("completed", await RunStatusAsync(chat));
        Assert.Equal("done", CallsOf(await MessagesAsync(chat)).Single().Prop("status").Str());
        Assert.Equal(1, chat.State.PlainRuns);
        await using var scope = chat.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var approval = await db.Approvals.SingleAsync(a => db.Runs.Any(r => r.Id == a.RunId && r.ThreadId == chat.ThreadId));
        Assert.Equal("model", approval.DecidedBy);
    }

    private void UseInstallScript()
    {
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index switch
        {
            0 => FakeModel.ToolCall("fake_install", new()),
            1 => FakeModel.ToolCall("fake_new", new(), "call-2"),
            _ => FakeModel.Text("Installed and used."),
        };
    }

    private void AssertNewToolOfferedInSecondTurn()
    {
        var offered = api.Model.Calls.Select(c => c.Options?.Tools?.Select(t => t.Name).ToList() ?? []).ToList();
        Assert.DoesNotContain("fake_new", offered[0]);
        Assert.Contains("fake_new", offered[1]);
    }

    [Fact]
    public async Task A_call_with_ToolsChanged_makes_a_new_tool_available_in_the_same_run()
    {
        var chat = await NewChatAsync();
        UseInstallScript();

        await SendAndWaitAsync(chat, "Install it and use the new tool.");

        Assert.Equal("completed", await RunStatusAsync(chat));
        Assert.Equal(["done", "done"], CallsOf(await MessagesAsync(chat)).Select(c => c.Prop("status").Str()));
        Assert.True(chat.State.Installed);
        AssertNewToolOfferedInSecondTurn();
    }

    [Fact]
    public async Task A_call_with_ToolsChanged_after_an_approval_makes_a_new_tool_available_in_the_same_run()
    {
        var chat = await NewChatAsync();
        await SetAskFirstAsync(chat, "fake_install", true);
        UseInstallScript();

        await SendAndWaitAsync(chat, "Install it and use the new tool.");

        Assert.Equal("waiting", await RunStatusAsync(chat));
        Assert.False(chat.State.Installed);
        await DecideAsync(chat, CallsOf(await MessagesAsync(chat)).First(), "approve");

        Assert.Equal("completed", await RunStatusAsync(chat));
        Assert.Equal(["done", "done"], CallsOf(await MessagesAsync(chat)).Select(c => c.Prop("status").Str()));
        Assert.True(chat.State.Installed);
        AssertNewToolOfferedInSecondTurn();
    }

    [Fact]
    public void Computer_tools_report_their_timeout_through_ITool()
    {
        ITool shell = new ShellTool(new SandboxHost(null), NullLogger<ShellTool>.Instance);
        Assert.Equal(TimeSpan.FromSeconds(310), shell.Timeout);

        ITool mcp = new ComputerMcpTool(new SandboxHost(null), Guid.NewGuid(), "tool", new ToolDefinition("x__tool", "A tool.", """{"type":"object"}"""));
        Assert.Equal(TimeSpan.FromSeconds(180), mcp.Timeout);
    }

    [Fact]
    public async Task A_tool_with_its_own_Timeout_gets_this_limit()
    {
        var chat = await NewChatAsync();
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index == 0
            ? FakeModel.ToolCall("fake_slow", new())
            : FakeModel.Text("Done.");

        await SendAndWaitAsync(chat, "Slow.");

        var call = CallsOf(await MessagesAsync(chat)).Single();
        Assert.Equal("error", call.Prop("status").Str());
        Assert.Contains("took too long", call.Prop("result").Str(), StringComparison.Ordinal);
        Assert.Equal("completed", await RunStatusAsync(chat));
    }
}
