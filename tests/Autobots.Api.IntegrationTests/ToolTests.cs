using System.Net;
using Autobots.Agent;
using Autobots.Agent.Tools;
using Autobots.Data.Persistence;
using Autobots.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;

namespace Autobots.Api.IntegrationTests;

/// <summary>A small web server with one public page. It counts the requests, so a test can see if a page was fetched.</summary>
internal sealed class PageServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private int _hits;

    private PageServer(WebApplication app, string url)
    {
        _app = app;
        Url = url;
    }

    public string Url { get; }

    public int Hits => Volatile.Read(ref _hits);

    public static async Task<PageServer> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        PageServer? server = null;
        app.MapGet("/page", () =>
        {
            Interlocked.Increment(ref server!._hits);
            return Results.Content("<html><head><title>Sample page</title><style>p{}</style></head><body><h1>Fresh bread</h1><p>The bakery opens at <b>7 am</b>.</p><script>alert(1)</script></body></html>", "text/html");
        });
        await app.StartAsync();
        var url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        server = new PageServer(app, url);
        return server;
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}

[Collection(ApiTestGroup.Name)]
public sealed class ToolTests(ApiFixture api)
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

    private static async Task AskFirstAsync(Chat chat, string tool)
    {
        var response = await chat.Client.PutJsonAsync($"/api/spaces/{chat.SpaceId}/bots/{chat.BotId}/tools/{tool}", new { askFirst = true });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task SendAndWaitAsync(Chat chat, string text)
    {
        var response = await chat.Client.PostJsonAsync($"/api/spaces/{chat.SpaceId}/threads/{chat.ThreadId}/messages", new { text });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        await api.Services.GetRequiredService<RunHost>().WhenIdleAsync();
    }

    private static async Task<JToken> MessagesAsync(Chat chat) =>
        await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/threads/{chat.ThreadId}/messages");

    private static async Task<string> RunStatusAsync(Chat chat) =>
        (await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/threads/{chat.ThreadId}/run")).Prop("status").Str()!;

    private static JToken CallOf(JToken messages) =>
        messages.Items().SelectMany(m => m.Prop("blocks").Items()).Single(b => b.Prop("type").Str() == "tool_call");

    private static string TextOfLast(JToken messages) => messages.Items().Last().Prop("blocks").At(0).Prop("text").Str()!;

    /// <summary>The model calls <c>web_fetch</c> at first. When it reads the result, it answers with text that holds the result.</summary>
    private FakeModel ModelThatFetches(string url) => api.Model.Use(_ => FakeModel.Tokens()).Fetching(url);

    private async Task DecideAsync(Chat chat, JToken call, string decision)
    {
        var response = await chat.Client.PostAsync($"/api/spaces/{chat.SpaceId}/approvals/{call.Prop("approvalId").Str()}/{decision}", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await api.Services.GetRequiredService<RunHost>().WhenIdleAsync();
    }

    [Fact]
    public async Task The_bot_fetches_a_page_and_the_chat_shows_the_call_and_the_summary()
    {
        await using var pages = await PageServer.StartAsync();
        var chat = await NewChatAsync();
        ModelThatFetches($"{pages.Url}/page");

        await SendAndWaitAsync(chat, "What is on the page?");

        var messages = await MessagesAsync(chat);
        var call = CallOf(messages);
        Assert.Equal("web_fetch", call.Prop("name").Str());
        Assert.Equal("done", call.Prop("status").Str());
        var result = call.Prop("result").Str()!;
        Assert.Contains("Fresh bread", result, StringComparison.Ordinal);
        Assert.Contains("7 am", result, StringComparison.Ordinal);
        Assert.DoesNotContain("alert(1)", result, StringComparison.Ordinal);
        Assert.Equal(1, pages.Hits);
        Assert.StartsWith("Summary: ", TextOfLast(messages), StringComparison.Ordinal);
        Assert.Equal("completed", await RunStatusAsync(chat));
    }

    [Fact]
    public async Task A_tool_that_asks_first_waits_and_a_denial_stops_the_fetch()
    {
        await using var pages = await PageServer.StartAsync();
        var chat = await NewChatAsync();
        await AskFirstAsync(chat, "web_fetch");
        ModelThatFetches($"{pages.Url}/page");

        await SendAndWaitAsync(chat, "What is on the page?");

        // The run waits and holds no process: the host is idle, the backup job is gone and the page was not fetched.
        Assert.Equal("waiting", await RunStatusAsync(chat));
        var call = CallOf(await MessagesAsync(chat));
        Assert.Equal("awaiting", call.Prop("status").Str());
        Assert.Equal(0, pages.Hits);
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
            Assert.False(await db.RunJobs.AnyAsync(j => db.Runs.Any(r => r.Id == j.RunId && r.ThreadId == chat.ThreadId)));
        }

        await DecideAsync(chat, call, "deny");

        var messages = await MessagesAsync(chat);
        Assert.Equal("denied", CallOf(messages).Prop("status").Str());
        Assert.Equal(0, pages.Hits);
        Assert.Equal("I did not fetch the page.", TextOfLast(messages));
        Assert.Equal("completed", await RunStatusAsync(chat));
        // A second decision with the opposite answer is refused. The same answer again is safe.
        var again = await chat.Client.PostAsync($"/api/spaces/{chat.SpaceId}/approvals/{call.Prop("approvalId").Str()}/approve", null);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        var same = await chat.Client.PostAsync($"/api/spaces/{chat.SpaceId}/approvals/{call.Prop("approvalId").Str()}/deny", null);
        Assert.Equal(HttpStatusCode.OK, same.StatusCode);
    }

    [Fact]
    public async Task An_approval_runs_the_tool_and_the_run_uses_the_pinned_models()
    {
        await using var pages = await PageServer.StartAsync();
        var chat = await NewChatAsync();
        await AskFirstAsync(chat, "web_fetch");
        ModelThatFetches($"{pages.Url}/page");

        await SendAndWaitAsync(chat, "What is on the page?");
        var call = CallOf(await MessagesAsync(chat));
        Assert.Equal("waiting", await RunStatusAsync(chat));
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var run = await scope.ServiceProvider.GetRequiredService<AutobotsDbContext>().Runs.SingleAsync(r => r.ThreadId == chat.ThreadId);
            Assert.NotNull(run.Checkpoint["main"]);
        }

        await DecideAsync(chat, call, "approve");

        var messages = await MessagesAsync(chat);
        Assert.Equal("done", CallOf(messages).Prop("status").Str());
        Assert.Equal(1, pages.Hits);
        Assert.StartsWith("Summary: ", TextOfLast(messages), StringComparison.Ordinal);
        // The attempt after the wait asked for the model that the first attempt pinned.
        var mains = api.Model.Requests.Where(r => r.Role == "main").ToList();
        Assert.Equal(2, mains.Count);
        Assert.Null(mains[0].Pin);
        Assert.NotNull(mains[1].Pin);
    }

    [Fact]
    public async Task Only_the_owner_of_the_chat_decides_on_an_approval()
    {
        await using var pages = await PageServer.StartAsync();
        var chat = await NewChatAsync();
        await AskFirstAsync(chat, "web_fetch");
        ModelThatFetches($"{pages.Url}/page");
        await SendAndWaitAsync(chat, "What is on the page?");
        var call = CallOf(await MessagesAsync(chat));

        var (stranger, _, _) = await TestAccounts.SignUpAsync(api);
        var response = await stranger.PostAsync($"/api/spaces/{chat.SpaceId}/approvals/{call.Prop("approvalId").Str()}/approve", null);

        Assert.True(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound);
        Assert.Equal("waiting", await RunStatusAsync(chat));
    }

    [Theory]
    [InlineData("DENY", "denied", 0)]
    [InlineData("APPROVE", "done", 1)]
    public async Task The_approval_model_decides_when_it_is_sure(string answer, string expected, int hits)
    {
        await using var pages = await PageServer.StartAsync();
        var chat = await NewChatAsync();
        await AskFirstAsync(chat, "web_fetch");
        ModelThatFetches($"{pages.Url}/page").ApprovalAnswer = answer;

        await SendAndWaitAsync(chat, "What is on the page?");

        Assert.Equal("completed", await RunStatusAsync(chat));
        Assert.Equal(expected, CallOf(await MessagesAsync(chat)).Prop("status").Str());
        Assert.Equal(hits, pages.Hits);
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var approval = await db.Approvals
            .SingleAsync(a => a.ToolName == "web_fetch" && db.Runs.Any(r => r.Id == a.RunId && r.ThreadId == chat.ThreadId));
        Assert.Equal("model", approval.DecidedBy);
    }

    [Fact]
    public async Task The_approval_model_hands_an_unsure_call_to_a_person()
    {
        await using var pages = await PageServer.StartAsync();
        var chat = await NewChatAsync();
        await AskFirstAsync(chat, "web_fetch");
        ModelThatFetches($"{pages.Url}/page").ApprovalAnswer = "ASK";

        await SendAndWaitAsync(chat, "What is on the page?");

        Assert.Equal("waiting", await RunStatusAsync(chat));
        Assert.Equal(0, pages.Hits);
    }

    [Fact]
    public async Task Web_search_is_off_until_a_provider_is_set_and_the_model_does_not_see_it()
    {
        var chat = await NewChatAsync();
        api.Model.Use(_ => FakeModel.Tokens("Hi."));

        var tools = await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/bots/{chat.BotId}/tools");
        Assert.False(tools.Items().Single(t => t.Prop("name").Str() == "web_search").Prop("available").Bool());
        Assert.True(tools.Items().Single(t => t.Prop("name").Str() == "web_fetch").Prop("available").Bool());
        // install_skill and install_mcp_server ask first by design. Every other tool does not.
        Assert.True(tools.Items().Single(t => t.Prop("name").Str() == "install_skill").Prop("askFirst").Bool());
        Assert.True(tools.Items().Single(t => t.Prop("name").Str() == "install_mcp_server").Prop("askFirst").Bool());
        Assert.All(tools.Items().Where(t => t.Prop("name").Str() is not ("install_skill" or "install_mcp_server")), t => Assert.False(t.Prop("askFirst").Bool()));

        await SendAndWaitAsync(chat, "Hello");

        var offered = api.Model.Calls[0].Options!.Tools!.Select(t => t.Name).ToList();
        Assert.Contains("web_fetch", offered);
        Assert.Contains("memory_search", offered);
        Assert.Contains("memory_write", offered);
        Assert.DoesNotContain("web_search", offered);
    }

    [Fact]
    public async Task The_fetch_tool_does_not_reach_a_private_address_unless_the_host_allows_it()
    {
        await using var pages = await PageServer.StartAsync();
        using var tool = new WebFetchTool(new WebToolOptions());

        var result = await tool.RunAsync(new JObject { ["url"] = $"{pages.Url}/page" }, null!, CancellationToken.None);

        Assert.Contains("private network", result.Text, StringComparison.Ordinal);
        Assert.Equal(0, pages.Hits);
        Assert.False(WebFetchTool.IsPublic(IPAddress.Parse("10.1.2.3")));
        Assert.False(WebFetchTool.IsPublic(IPAddress.Parse("169.254.169.254")));
        Assert.False(WebFetchTool.IsPublic(IPAddress.Parse("::1")));
        Assert.False(WebFetchTool.IsPublic(IPAddress.Parse("::ffff:192.168.1.1")));
        Assert.True(WebFetchTool.IsPublic(IPAddress.Parse("93.184.216.34")));
    }

    [Fact]
    public async Task A_bad_url_gives_an_error_result_that_the_model_can_read()
    {
        var chat = await NewChatAsync();
        api.Model.Use(_ => FakeModel.Tokens()).Fetching("not a url");

        await SendAndWaitAsync(chat, "Fetch it");

        var call = CallOf(await MessagesAsync(chat));
        Assert.Equal("error", call.Prop("status").Str());
        Assert.Contains("url", call.Prop("result").Str(), StringComparison.Ordinal);
        Assert.Equal("completed", await RunStatusAsync(chat));
    }

    [Fact]
    public async Task The_memory_tools_save_and_read_a_fact()
    {
        var chat = await NewChatAsync();
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index switch
        {
            0 => FakeModel.ToolCall("memory_write", new() { ["fact"] = "The user likes tea." }),
            1 => FakeModel.ToolCall("memory_search", new() { ["query"] = "tea" }, "call-2"),
            _ => FakeModel.Text($"Memory: {ResultOf(call)}"),
        };

        await SendAndWaitAsync(chat, "Remember that I like tea.");

        Assert.Contains("The user likes tea.", TextOfLast(await MessagesAsync(chat)), StringComparison.Ordinal);
    }

    /// <summary>The text of the last tool result that the model got.</summary>
    internal static string ResultOf(FakeCall call) =>
        call.Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Last().Result?.ToString() ?? "";
}

internal static class FakeModelTools
{
    /// <summary>The model calls <c>web_fetch</c> with the url, then answers from the result. A denied call gets a short answer.</summary>
    public static FakeModel Fetching(this FakeModel model, string url)
    {
        model.UpdateScript = call =>
        {
            if (call.Index == 0)
            {
                return FakeModel.ToolCall("web_fetch", new() { ["url"] = url });
            }

            var result = ToolTests.ResultOf(call);
            return FakeModel.Text(result.Contains("did not allow", StringComparison.Ordinal) ? "I did not fetch the page." : $"Summary: {result}");
        };
        return model;
    }
}
