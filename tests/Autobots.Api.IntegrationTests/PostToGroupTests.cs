using System.Net;
using Autobots.Agent;
using Autobots.Agent.Tools;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Autobots.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;

namespace Autobots.Api.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public sealed class PostToGroupTests(ApiFixture api)
{
    private sealed record Setup(HttpClient Client, string SpaceId, Guid AccountId, Dictionary<string, Guid> Bots, Guid GroupId);

    private async Task<Setup> SetupAsync(string leadName, string groupName = "Trio", params string[] names)
    {
        var (client, _, accountId) = await TestAccounts.SignUpAsync(api);
        var spaceId = (await client.GetTokenAsync("/api/spaces")).Items().First().Prop("id").Str()!;
        var descriptions = new Dictionary<string, string>
        {
            ["Planner"] = "Plans the work.",
            ["Coder"] = "Writes the code.",
            ["Researcher"] = "Finds facts.",
            ["Alpha"] = "Helps.",
            ["Beta"] = "Helps.",
        };
        var bots = new Dictionary<string, Guid>();
        foreach (var name in names)
        {
            var response = await client.PostJsonAsync($"/api/spaces/{spaceId}/bots", new { name, description = descriptions.GetValueOrDefault(name, "Helps."), instructions = "Be brief.", color = "blue" });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            bots[name] = Guid.Parse((await response.Content.ReadTokenAsync()).Prop("id").Str()!);
        }

        var group = await client.PostJsonAsync($"/api/spaces/{spaceId}/groups", new { name = groupName, leadBotId = bots[leadName], botIds = bots.Values.ToArray() });
        Assert.Equal(HttpStatusCode.Created, group.StatusCode);
        return new Setup(client, spaceId, Guid.Parse(accountId), bots, Guid.Parse((await group.Content.ReadTokenAsync()).Prop("id").Str()!));
    }

    private static async Task<Guid> NewBotChatAsync(Setup setup, string botName)
    {
        var response = await setup.Client.PostJsonAsync($"/api/spaces/{setup.SpaceId}/threads", new { botId = setup.Bots[botName] });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return Guid.Parse((await response.Content.ReadTokenAsync()).Prop("id").Str()!);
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

    private async Task<List<ChatThread>> GroupThreadsAsync(Setup setup)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AutobotsDbContext>().Threads
            .Where(t => t.GroupId == setup.GroupId).OrderBy(t => t.CreatedAt).ToListAsync();
    }

    private async Task WhenIdleAsync() => await api.Services.GetRequiredService<RunHost>().WhenIdleAsync();

    private static string TextOf(JToken message) => message.Prop("blocks").At(0).Prop("text").Str()!;

    private static string? BotIdOf(JToken message) => message.Prop("botId").Str();

    private static string BotName(FakeCall call)
    {
        var line = call.Messages[0].Text.Split('\n').First(l => l.StartsWith("Your name is ", StringComparison.Ordinal));
        return line["Your name is ".Length..].TrimEnd('.');
    }

    private static bool HasResult(FakeCall call) => call.Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Any();

    private static JToken CallOf(JToken messages) =>
        messages.Items().SelectMany(m => m.Prop("blocks").Items()).Single(b => b.Prop("type").Str() == "tool_call");

    /// <summary>The author calls <c>post_to_group</c> once, then answers. The other bots answer with their name.</summary>
    private async Task<(Guid OwnThreadId, Guid GroupThreadId)> HandOverAsync(Setup setup, string author, string message, string title)
    {
        var ownThreadId = await NewBotChatAsync(setup, author);
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => BotName(call) == author && !HasResult(call)
            ? FakeModel.ToolCall("post_to_group", new() { ["group"] = "Trio", ["title"] = title, ["message"] = message })
            : FakeModel.Text(BotName(call) == author ? "Handed over." : $"{BotName(call)} done.");
        await SendAsync(setup, ownThreadId, "Hand it over.");
        await WhenIdleAsync();
        var thread = Assert.Single(await GroupThreadsAsync(setup));
        Assert.Equal(setup.AccountId, thread.AccountId);
        Assert.Equal(title, thread.Title);
        return (ownThreadId, thread.Id);
    }

    private async Task<ToolOutput> RunToolAsync(Setup setup, string botName, Guid threadId, Guid runId, string callId, string group, string title, string message)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var registry = scope.ServiceProvider.GetRequiredService<ToolRegistry>();
        var tools = await registry.ForBotAsync(setup.Bots[botName], true, true, CancellationToken.None);
        var tool = tools.Single(t => t.Definition.Name == "post_to_group");
        var context = new ToolContext(scope.ServiceProvider, Guid.Parse(setup.SpaceId), setup.Bots[botName], threadId, setup.AccountId, runId, callId);
        return await tool.RunAsync(new JObject { ["group"] = group, ["title"] = title, ["message"] = message }, context, CancellationToken.None);
    }

    [Fact]
    public async Task A_bot_in_its_own_chat_hands_work_to_a_tagged_bot_in_a_new_group_chat()
    {
        var setup = await SetupAsync("Planner", "Trio", "Planner", "Coder", "Researcher");
        var (ownThreadId, groupThreadId) = await HandOverAsync(setup, "Coder", "@Planner build the thing", "Build it");

        var description = api.Model.Calls[0].Options!.Tools!.Single(t => t.Name == "post_to_group").Description!;
        Assert.Contains("- Trio:", description, StringComparison.Ordinal);
        Assert.Contains("Planner: Plans the work. (lead)", description, StringComparison.Ordinal);
        Assert.Contains("Researcher: Finds facts.", description, StringComparison.Ordinal);
        Assert.DoesNotContain("Coder", description, StringComparison.Ordinal);

        var groupMessages = await MessagesAsync(setup, groupThreadId);
        Assert.Equal(2, groupMessages.Items().Count());
        Assert.Equal("bot", groupMessages.At(0).Prop("role").Str());
        Assert.Equal(setup.Bots["Coder"].ToString(), BotIdOf(groupMessages.At(0)));
        Assert.Equal("@Planner build the thing", TextOf(groupMessages.At(0)));
        Assert.Equal(setup.Bots["Planner"].ToString(), BotIdOf(groupMessages.At(1)));
        Assert.Equal("Planner done.", TextOf(groupMessages.At(1)));

        var runs = Assert.Single(await RunsAsync(groupThreadId));
        Assert.Equal(setup.Bots["Planner"], runs.BotId);
        Assert.Equal("handoff", runs.Trigger);

        var call = CallOf(await MessagesAsync(setup, ownThreadId));
        Assert.Equal("done", call.Prop("status").Str());
        Assert.Equal("Opened the chat \"Build it\" in the group Trio. Planner started.", call.Prop("result").Str());
    }

    [Fact]
    public async Task No_tag_starts_the_lead()
    {
        var setup = await SetupAsync("Planner", "Trio", "Planner", "Coder", "Researcher");
        var (_, groupThreadId) = await HandOverAsync(setup, "Coder", "Do the work.", "Work");

        var run = Assert.Single(await RunsAsync(groupThreadId));
        Assert.Equal(setup.Bots["Planner"], run.BotId);
    }

    [Fact]
    public async Task When_the_author_is_the_lead_another_member_starts()
    {
        var setup = await SetupAsync("Planner", "Trio", "Planner", "Coder", "Researcher");
        var (_, groupThreadId) = await HandOverAsync(setup, "Planner", "Do the work.", "Work");

        var run = Assert.Single(await RunsAsync(groupThreadId));
        Assert.Equal(setup.Bots["Coder"], run.BotId);
    }

    [Fact]
    public async Task The_same_run_and_call_ids_open_one_chat_and_one_run()
    {
        var setup = await SetupAsync("Planner", "Trio", "Planner", "Coder", "Researcher");
        var ownThreadId = await NewBotChatAsync(setup, "Coder");
        api.Model.Use(_ => FakeModel.Tokens("Planner done."));
        var runId = Guid.NewGuid();
        var first = await RunToolAsync(setup, "Coder", ownThreadId, runId, "call-1", "Trio", "Build it", "@Planner build the thing");
        var second = await RunToolAsync(setup, "Coder", ownThreadId, runId, "call-1", "Trio", "Build it", "@Planner build the thing");
        await WhenIdleAsync();

        Assert.Equal(first.Text, second.Text);
        Assert.Contains("Planner started.", first.Text, StringComparison.Ordinal);
        var groupThread = Assert.Single(await GroupThreadsAsync(setup));
        var run = Assert.Single(await RunsAsync(groupThread.Id));
        Assert.Equal(setup.Bots["Planner"], run.BotId);
        var messages = await MessagesAsync(setup, groupThread.Id);
        Assert.Equal("@Planner build the thing", TextOf(messages.At(0)));
    }

    [Fact]
    public async Task The_tool_refuses_unknown_groups_other_groups_and_group_chats()
    {
        var setup = await SetupAsync("Planner", "Trio", "Planner", "Coder", "Researcher");
        await SetupAsync("Alpha", "Other", "Alpha", "Beta");
        var ownThreadId = await NewBotChatAsync(setup, "Coder");

        var unknown = await Assert.ThrowsAsync<ToolInputException>(() =>
            RunToolAsync(setup, "Coder", ownThreadId, Guid.NewGuid(), "call-1", "Nope", "Title", "Do it."));
        Assert.Equal("You are not in a group with the name Nope.", unknown.Message);

        var foreign = await Assert.ThrowsAsync<ToolInputException>(() =>
            RunToolAsync(setup, "Coder", ownThreadId, Guid.NewGuid(), "call-2", "Other", "Title", "Do it."));
        Assert.Equal("You are not in a group with the name Other.", foreign.Message);

        var groupThreadId = await NewGroupChatAsync(setup);
        var inGroup = await Assert.ThrowsAsync<ToolInputException>(() =>
            RunToolAsync(setup, "Coder", groupThreadId, Guid.NewGuid(), "call-3", "Trio", "Title", "Do it."));
        Assert.Equal("You are in a group chat already. Tag a bot here with @Name.", inGroup.Message);

        await Assert.ThrowsAsync<ToolInputException>(() =>
            RunToolAsync(setup, "Coder", ownThreadId, Guid.NewGuid(), "call-4", "", "Title", "Do it."));
        await Assert.ThrowsAsync<ToolInputException>(() =>
            RunToolAsync(setup, "Coder", ownThreadId, Guid.NewGuid(), "call-5", "Trio", new string('x', 81), "Do it."));
        await Assert.ThrowsAsync<ToolInputException>(() =>
            RunToolAsync(setup, "Coder", ownThreadId, Guid.NewGuid(), "call-6", "Trio", "Title", new string('x', 20001)));

        Assert.Equal(groupThreadId, Assert.Single(await GroupThreadsAsync(setup)).Id);
    }

    [Fact]
    public async Task A_bot_with_no_group_does_not_get_the_tool()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = (await client.GetTokenAsync("/api/spaces")).Items().First().Prop("id").Str()!;
        var bot = await client.PostJsonAsync($"/api/spaces/{spaceId}/bots", new { name = "Helper", instructions = "Be brief.", color = "blue" });
        Assert.Equal(HttpStatusCode.Created, bot.StatusCode);
        var botId = Guid.Parse((await bot.Content.ReadTokenAsync()).Prop("id").Str()!);

        await using var scope = api.Services.CreateAsyncScope();
        var tools = await scope.ServiceProvider.GetRequiredService<ToolRegistry>().ForBotAsync(botId, true, true, CancellationToken.None);
        Assert.DoesNotContain(tools, t => t.Definition.Name == "post_to_group");
    }
}
