using System.Net;
using Autobots.Agent;
using Autobots.Agent.Computers;
using Autobots.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;

namespace Autobots.Api.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public sealed class ComputerSetupTests(ApiFixture api)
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

    private async Task SendAndWaitAsync(Chat chat, string text)
    {
        var response = await chat.Client.PostJsonAsync($"/api/spaces/{chat.SpaceId}/threads/{chat.ThreadId}/messages", new { text });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        await api.Services.GetRequiredService<RunHost>().WhenIdleAsync();
    }

    private async Task RunShellAsync(Chat chat, string text = "Run it.")
    {
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index == 0
            ? FakeModel.ToolCall("shell", new() { ["command"] = "echo hi" })
            : FakeModel.Text("Ok.");
        await SendAndWaitAsync(chat, text);
        Assert.Equal("done", (await CallsAsync(chat)).Last().Prop("status").Str());
    }

    private static async Task<List<JToken>> CallsAsync(Chat chat) =>
        [.. (await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/threads/{chat.ThreadId}/messages"))
            .Items().SelectMany(m => m.Prop("blocks").Items()).Where(b => b.Prop("type").Str() == "tool_call")];

    private static async Task<string> AddSkillAsync(Chat chat, string name, string description, string instructions, List<object>? files = null)
    {
        var response = await chat.Client.PostJsonAsync($"/api/spaces/{chat.SpaceId}/skills",
            new { name, description, instructions, files = files ?? new List<object>() });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadTokenAsync()).Prop("id").Str()!;
    }

    private static async Task AttachAsync(Chat chat, string skillId)
    {
        var response = await chat.Client.PutJsonAsync($"/api/spaces/{chat.SpaceId}/bots/{chat.BotId}/skills/{skillId}", null);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private int PythonCommands() => api.Sandbox.Commands.Count(c => c[0] == "python3");

    [Fact]
    public async Task A_tool_call_writes_the_attached_skill_with_a_skill_md()
    {
        var chat = await NewChatAsync();
        var skillId = await AddSkillAsync(chat, "PDF Report", "Reports in PDF.", "Make the report.",
            [new { path = "notes.txt", content = "plain notes" }]);
        await AttachAsync(chat, skillId);

        await RunShellAsync(chat);

        Assert.Equal(skillId, api.Sandbox.SetupSkills["pdf-report"]);
        var package = api.Sandbox.SetupPackages["pdf-report"];
        Assert.Contains("\"path\":\"SKILL.md\"", package, StringComparison.Ordinal);
        Assert.Contains("pdf-report", package, StringComparison.Ordinal);
        Assert.Contains("Reports in PDF.", package, StringComparison.Ordinal);
        Assert.Contains("Make the report.", package, StringComparison.Ordinal);
        Assert.Contains("notes.txt", package, StringComparison.Ordinal);
        Assert.True(PythonCommands() >= 2);
    }

    [Fact]
    public async Task A_second_call_sends_no_setup_command()
    {
        var chat = await NewChatAsync();
        var skillId = await AddSkillAsync(chat, "PDF Report", "", "Make the report.");
        await AttachAsync(chat, skillId);

        await RunShellAsync(chat, "First.");
        var commands = PythonCommands();
        Assert.Equal(skillId, api.Sandbox.SetupSkills["pdf-report"]);

        await RunShellAsync(chat, "Second.");

        Assert.Equal(commands, PythonCommands());
    }

    [Fact]
    public async Task A_detach_removes_the_skill_at_once()
    {
        var chat = await NewChatAsync();
        var skillId = await AddSkillAsync(chat, "PDF Report", "", "Make the report.");
        await AttachAsync(chat, skillId);
        await RunShellAsync(chat, "First.");
        Assert.Equal(skillId, api.Sandbox.SetupSkills["pdf-report"]);
        var commands = PythonCommands();

        var response = await chat.Client.DeleteAsync($"/api/spaces/{chat.SpaceId}/bots/{chat.BotId}/skills/{skillId}");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        Assert.True(PythonCommands() > commands);
        Assert.Empty(api.Sandbox.SetupSkills);
        Assert.Empty(api.Sandbox.SetupPackages);
        var afterDetach = PythonCommands();

        await RunShellAsync(chat, "Second.");

        Assert.Equal(afterDetach, PythonCommands());
        Assert.Empty(api.Sandbox.SetupSkills);
    }

    [Fact]
    public async Task A_failure_lets_the_tool_call_end_and_the_next_call_tries_again()
    {
        var chat = await NewChatAsync();
        var skillId = await AddSkillAsync(chat, "PDF Report", "", "Make the report.");
        await AttachAsync(chat, skillId);
        api.Sandbox.SetupApplyFails = true;

        await RunShellAsync(chat, "First.");
        Assert.Empty(api.Sandbox.SetupSkills);

        api.Sandbox.SetupApplyFails = false;
        await RunShellAsync(chat, "Second.");

        Assert.Equal(skillId, api.Sandbox.SetupSkills["pdf-report"]);
    }

    [Fact]
    public async Task A_bot_without_skills_sends_no_python_command()
    {
        var chat = await NewChatAsync();

        await RunShellAsync(chat);

        Assert.Equal(0, PythonCommands());
        Assert.Empty(api.Sandbox.SetupSkills);
    }

    [Fact]
    public async Task Load_skill_names_the_folder_on_the_computer()
    {
        var chat = await NewChatAsync();
        var skillId = await AddSkillAsync(chat, "PDF Report", "Reports in PDF.", "Make the report.",
            [new { path = "notes.txt", content = "do-not-show-me" }]);
        await AttachAsync(chat, skillId);

        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index == 0
            ? FakeModel.ToolCall("load_skill", new() { ["name"] = "PDF Report" })
            : FakeModel.Text("Ok.");
        await SendAndWaitAsync(chat, "Load the skill.");

        var result = (await CallsAsync(chat)).Single().Prop("result").Str()!;
        Assert.Contains("Make the report.", result, StringComparison.Ordinal);
        Assert.Contains("notes.txt", result, StringComparison.Ordinal);
        Assert.Contains("The files are in ~/.agents/skills/pdf-report on your computer.", result, StringComparison.Ordinal);
        Assert.DoesNotContain("do-not-show-me", result, StringComparison.Ordinal);
    }

    [Fact]
    public void Slugs_gives_a_number_to_the_second_skill_with_the_same_slug()
    {
        var first = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var second = Guid.Parse("00000000-0000-0000-0000-000000000002");
        var slugs = ComputerSetup.Slugs([
            (second, "My Skill!", new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero)),
            (first, "My Skill!", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)),
        ]);

        Assert.Equal("my-skill", slugs[first]);
        Assert.Equal("my-skill-2", slugs[second]);
    }
}
