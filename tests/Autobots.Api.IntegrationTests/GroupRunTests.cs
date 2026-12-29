using System.Net;
using System.Runtime.CompilerServices;
using Autobots.Agent;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Autobots.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;

namespace Autobots.Api.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public sealed class GroupRunTests(ApiFixture api)
{
    private sealed record Setup(HttpClient Client, string SpaceId, Dictionary<string, Guid> Bots, Guid GroupId);

    private async Task<Setup> SetupAsync(string leadName, params string[] names)
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = (await client.GetTokenAsync("/api/spaces")).Items().First().Prop("id").Str()!;
        var bots = new Dictionary<string, Guid>();
        foreach (var name in names)
        {
            var response = await client.PostJsonAsync($"/api/spaces/{spaceId}/bots", new { name, instructions = "Be brief.", color = "blue" });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            bots[name] = Guid.Parse((await response.Content.ReadTokenAsync()).Prop("id").Str()!);
        }

        var group = await client.PostJsonAsync($"/api/spaces/{spaceId}/groups", new { name = "Trio", leadBotId = bots[leadName], botIds = bots.Values.ToArray() });
        Assert.Equal(HttpStatusCode.Created, group.StatusCode);
        return new Setup(client, spaceId, bots, Guid.Parse((await group.Content.ReadTokenAsync()).Prop("id").Str()!));
    }

    private static async Task<Guid> NewGroupChatAsync(Setup setup)
    {
        var response = await setup.Client.PostJsonAsync($"/api/spaces/{setup.SpaceId}/threads", new { groupId = setup.GroupId });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return Guid.Parse((await response.Content.ReadTokenAsync()).Prop("id").Str()!);
    }

    private static async Task SendAsync(Setup setup, Guid threadId, string text)
    {
        var response = await setup.Client.PostJsonAsync($"/api/spaces/{setup.SpaceId}/threads/{threadId}/messages", new { text });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task<JToken> MessagesAsync(Setup setup, Guid threadId) =>
        await setup.Client.GetTokenAsync($"/api/spaces/{setup.SpaceId}/threads/{threadId}/messages");

    private async Task<List<Run>> RunsAsync(Guid threadId)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AutobotsDbContext>().Runs
            .Where(r => r.ThreadId == threadId).OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).ToListAsync();
    }

    private async Task WhenIdleAsync() => await api.Services.GetRequiredService<RunHost>().WhenIdleAsync();

    private static string TextOf(JToken message) => message.Prop("blocks").At(0).Prop("text").Str()!;

    private static string? BotIdOf(JToken message) => message.Prop("botId").Str();

    /// <summary>The name of the bot from the identity line of the first system message.</summary>
    private static string BotName(FakeCall call)
    {
        var line = call.Messages[0].Text.Split('\n').First(l => l.StartsWith("Your name is ", StringComparison.Ordinal));
        return line["Your name is ".Length..].TrimEnd('.');
    }

    private static bool Sees(FakeCall call, string text) => call.Messages.Any(m => m.Text.Contains(text, StringComparison.Ordinal));

    [Fact]
    public async Task The_lead_tags_a_bot_and_the_answer_comes_back_to_the_lead()
    {
        var setup = await SetupAsync("Planner", "Planner", "Coder");
        var threadId = await NewGroupChatAsync(setup);
        api.Model.Use(call => BotName(call) switch
        {
            "Planner" => Sees(call, "[Coder]") ? FakeModel.Tokens("All done.") : FakeModel.Tokens("@Coder build it"),
            _ => FakeModel.Tokens("Done"),
        });

        await SendAsync(setup, threadId, "Build it please.");
        await WhenIdleAsync();

        var messages = await MessagesAsync(setup, threadId);
        Assert.Equal(4, messages.Items().Count());
        Assert.Equal("user", messages.At(0).Prop("role").Str());
        Assert.Equal("Build it please.", TextOf(messages.At(0)));
        Assert.Equal(setup.Bots["Planner"].ToString(), BotIdOf(messages.At(1)));
        Assert.Equal("@Coder build it", TextOf(messages.At(1)));
        Assert.Equal(setup.Bots["Coder"].ToString(), BotIdOf(messages.At(2)));
        Assert.Equal("Done", TextOf(messages.At(2)));
        Assert.Equal(setup.Bots["Planner"].ToString(), BotIdOf(messages.At(3)));
        Assert.Equal("All done.", TextOf(messages.At(3)));

        var runs = await RunsAsync(threadId);
        Assert.Equal([setup.Bots["Planner"], setup.Bots["Coder"], setup.Bots["Planner"]], runs.Select(r => r.BotId));
        Assert.Equal(["message", "handoff", "handoff"], runs.Select(r => r.Trigger));
        Assert.All(runs, r => Assert.Equal("completed", r.Status));
    }

    [Fact]
    public async Task A_bot_sees_its_own_messages_as_assistant_and_others_as_user_with_the_name()
    {
        await using var pages = await PageServer.StartAsync();
        var setup = await SetupAsync("Planner", "Planner", "Coder");
        var threadId = await NewGroupChatAsync(setup);
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => BotName(call) switch
        {
            "Planner" => FakeModel.Text("Planner summary."),
            _ => call.Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Any()
                ? FakeModel.Text($"Fetched: {ToolTests.ResultOf(call)}")
                : FakeModel.ToolCall("web_fetch", new() { ["url"] = $"{pages.Url}/page" }),
        };

        await SendAsync(setup, threadId, "@Coder fetch the page");
        await WhenIdleAsync();
        await SendAsync(setup, threadId, "@Planner summarize");
        await WhenIdleAsync();

        var plannerCall = api.Model.Calls.Single(c => BotName(c) == "Planner");
        Assert.Contains(plannerCall.Messages, m => m.Role == ChatRole.User && m.Text == "[Person]\n@Coder fetch the page");
        Assert.Contains(plannerCall.Messages, m => m.Role == ChatRole.User && m.Text.StartsWith("[Coder]\nFetched: ", StringComparison.Ordinal));
        Assert.DoesNotContain(plannerCall.Messages, m => m.Role == ChatRole.Assistant);
        Assert.DoesNotContain(plannerCall.Messages.SelectMany(m => m.Contents), c => c is FunctionCallContent or FunctionResultContent);

        var coderSecond = api.Model.Calls.Where(c => BotName(c) == "Coder").Single(c => c.Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Any());
        Assert.Contains(coderSecond.Messages, m => m.Role == ChatRole.Assistant && m.Contents.OfType<FunctionCallContent>().Any());
        Assert.Equal(1, pages.Hits);
    }

    [Fact]
    public async Task Two_tags_start_two_runs_at_once_and_both_answers_wake_the_asker()
    {
        for (var round = 0; round < 3; round++)
        {
            var setup = await SetupAsync("Planner", "Planner", "Coder", "Researcher");
            var threadId = await NewGroupChatAsync(setup);
            var coderStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var researcherStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            api.Model.Use(call => BotName(call) switch
            {
                "Planner" => Sees(call, "[Coder]") && Sees(call, "[Researcher]") ? FakeModel.Tokens("Both done.") : Sees(call, "[Coder]") || Sees(call, "[Researcher]") ? FakeModel.Tokens("One done.") : FakeModel.Tokens("@Coder do A and @Researcher do B"),
                "Coder" => GatedAsync("Coder", coderStarted, release),
                _ => GatedAsync("Researcher", researcherStarted, release),
            });

            await SendAsync(setup, threadId, "Do both.");
            await Task.WhenAll(coderStarted.Task, researcherStarted.Task);
            release.SetResult();
            await WhenIdleAsync();

            var messages = await MessagesAsync(setup, threadId);
            Assert.Equal("Do both.", TextOf(messages.At(0)));
            Assert.Equal("@Coder do A and @Researcher do B", TextOf(messages.At(1)));
            Assert.Equal(["Coder done", "Researcher done"], messages.Items().Skip(2).Take(2).Select(TextOf).OrderBy(t => t, StringComparer.Ordinal));
            Assert.Equal("Both done.", TextOf(messages.Items().Last()));
            Assert.Equal(setup.Bots["Planner"].ToString(), BotIdOf(messages.Items().Last()));
            Assert.Contains(api.Model.Calls, c => BotName(c) == "Planner" && Sees(c, "[Coder]") && Sees(c, "[Researcher]"));

            var runs = await RunsAsync(threadId);
            Assert.Contains(runs, r => r.BotId == setup.Bots["Coder"]);
            Assert.Contains(runs, r => r.BotId == setup.Bots["Researcher"]);
            Assert.All(runs, r => Assert.Equal("completed", r.Status));
        }
    }

    private static async IAsyncEnumerable<string> GatedAsync(string word, TaskCompletionSource started, TaskCompletionSource release)
    {
        yield return word;
        started.TrySetResult();
        await release.Task;
        yield return " done";
    }

    [Fact]
    public async Task A_tag_during_a_reply_makes_the_same_run_do_one_more_turn()
    {
        var setup = await SetupAsync("Planner", "Planner", "Coder");
        var threadId = await NewGroupChatAsync(setup);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.Model.Use(call => Sees(call, "new instruction")
            ? FakeModel.Tokens("Second reply.")
            : FirstAsync());
        async IAsyncEnumerable<string> FirstAsync()
        {
            yield return "First";
            started.TrySetResult();
            await gate.Task;
            yield return " reply.";
        }

        await SendAsync(setup, threadId, "@Planner start");
        await started.Task;
        await SendAsync(setup, threadId, "@Planner new instruction");
        gate.SetResult();
        await WhenIdleAsync();

        Assert.Single(await RunsAsync(threadId));
        Assert.Equal(2, api.Model.Calls.Count);
        Assert.DoesNotContain(api.Model.Calls[0].Messages, m => m.Text.Contains("new instruction", StringComparison.Ordinal));
        Assert.Contains(api.Model.Calls[1].Messages, m => m.Text == "[Person]\n@Planner new instruction");
        var messages = await MessagesAsync(setup, threadId);
        Assert.Equal(["@Planner start", "First reply.", "@Planner new instruction", "Second reply."], messages.Items().Select(TextOf));
    }

    [Fact]
    public async Task A_tool_with_AsksFirst_waits_in_a_group_even_with_the_question_off()
    {
        var setup = await SetupAsync("Planner", "Planner", "Coder");
        var threadId = await NewGroupChatAsync(setup);
        var turnOff = await setup.Client.PutJsonAsync($"/api/spaces/{setup.SpaceId}/bots/{setup.Bots["Planner"]}/tools/install_skill", new { askFirst = false });
        Assert.Equal(HttpStatusCode.OK, turnOff.StatusCode);
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => BotName(call) switch
        {
            "Planner" => call.Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Any()
                ? FakeModel.Text("Planner did not install it.")
                : FakeModel.ToolCall("install_skill", new()),
            _ => FakeModel.Text("Coder done."),
        };

        await SendAsync(setup, threadId, "@Planner install it");
        await WhenIdleAsync();

        var waiting = Assert.Single(await RunsAsync(threadId), r => r.BotId == setup.Bots["Planner"]);
        Assert.Equal("waiting", waiting.Status);
        var call = (await MessagesAsync(setup, threadId)).Items().SelectMany(m => m.Prop("blocks").Items())
            .Single(b => b.Prop("type").Str() == "tool_call");
        Assert.Equal("awaiting", call.Prop("status").Str());

        await SendAsync(setup, threadId, "@Coder hello");
        await WhenIdleAsync();

        var coder = Assert.Single(await RunsAsync(threadId), r => r.BotId == setup.Bots["Coder"]);
        Assert.Equal("completed", coder.Status);
        Assert.Equal("waiting", (await RunsAsync(threadId)).Single(r => r.BotId == setup.Bots["Planner"]).Status);

        var decide = await setup.Client.PostAsync($"/api/spaces/{setup.SpaceId}/approvals/{call.Prop("approvalId").Str()}/deny", null);
        Assert.Equal(HttpStatusCode.OK, decide.StatusCode);
        await WhenIdleAsync();

        var messages = await MessagesAsync(setup, threadId);
        Assert.Equal("denied", messages.Items().SelectMany(m => m.Prop("blocks").Items()).Single(b => b.Prop("type").Str() == "tool_call").Prop("status").Str());
        Assert.Equal("Planner did not install it.", TextOf(messages.Items().Last()));
    }

    [Fact]
    public async Task Stop_during_a_reply_starts_no_other_bot()
    {
        var setup = await SetupAsync("Planner", "Planner", "Coder");
        var threadId = await NewGroupChatAsync(setup);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.Model.Use(call => BlockAsync(call));
        async IAsyncEnumerable<string> BlockAsync(FakeCall call)
        {
            yield return "Part @Coder build it";
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, call.Cancellation);
            yield return "never";
        }

        await SendAsync(setup, threadId, "Build it.");
        await started.Task;
        var stop = await setup.Client.PostAsync($"/api/spaces/{setup.SpaceId}/threads/{threadId}/run/stop", null);
        Assert.Equal(HttpStatusCode.NoContent, stop.StatusCode);
        await WhenIdleAsync();

        var runs = await RunsAsync(threadId);
        var run = Assert.Single(runs);
        Assert.Equal(setup.Bots["Planner"], run.BotId);
        Assert.Equal("cancelled", run.Status);
        var messages = await MessagesAsync(setup, threadId);
        Assert.Equal(2, messages.Items().Count());
        Assert.Equal("Part @Coder build it", TextOf(messages.At(1)));
    }

    [Fact]
    public async Task Two_bots_that_tag_each_other_stop_at_the_reply_limit()
    {
        var options = api.Services.GetRequiredService<RunOptions>();
        var previous = options.MaxGroupReplies;
        options.MaxGroupReplies = 2;
        try
        {
            var setup = await SetupAsync("Planner", "Planner", "Coder");
            var threadId = await NewGroupChatAsync(setup);
            api.Model.Use(call => BotName(call) == "Planner" ? FakeModel.Tokens("@Coder next") : FakeModel.Tokens("@Planner next"));

            await SendAsync(setup, threadId, "Start.");
            await WhenIdleAsync();

            Assert.Equal(2, (await RunsAsync(threadId)).Count);
            var messages = await MessagesAsync(setup, threadId);
            Assert.Equal("Start.", TextOf(messages.At(0)));
            Assert.Equal("@Coder next", TextOf(messages.At(1)));
            Assert.Equal("@Planner next", TextOf(messages.At(2)));
            var limit = Assert.Single(messages.Items(), m => m.Prop("role").Str() == "system");
            Assert.Contains("after 2 replies", TextOf(limit), StringComparison.Ordinal);
        }
        finally
        {
            options.MaxGroupReplies = previous;
        }
    }
}
