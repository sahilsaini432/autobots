using Autobots.Serialization;
using Autobots.Agent;
using Autobots.Agent.Computers;
using Autobots.Agent.Tools;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;

namespace Autobots.Api.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public sealed class ComputerTests(ApiFixture api)
{
    private sealed record Chat(HttpClient Client, string SpaceId, string BotId, Guid ThreadId);

    private async Task<Chat> NewChatAsync(string botName = "Helper Bot")
    {
        api.Sandbox.Reset();
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = (await client.GetTokenAsync("/api/spaces")).Items().First().Prop("id").Str()!;
        var bot = await client.PostJsonAsync($"/api/spaces/{spaceId}/bots", new { name = botName, instructions = "Be brief.", color = "blue", usesComputer = true });
        var botId = (await bot.Content.ReadTokenAsync()).Prop("id").Str()!;
        var thread = await client.PostJsonAsync($"/api/spaces/{spaceId}/threads", new { botId });
        return new Chat(client, spaceId, botId, Guid.Parse((await thread.Content.ReadTokenAsync()).Prop("id").Str()!));
    }

    private async Task SendAndWaitAsync(Chat chat, string text)
    {
        var response = await chat.Client.PostJsonAsync($"/api/spaces/{chat.SpaceId}/threads/{chat.ThreadId}/messages", new { text });
        Assert.Equal(System.Net.HttpStatusCode.Created, response.StatusCode);
        await api.Services.GetRequiredService<RunHost>().WhenIdleAsync();
    }

    private static async Task<List<JToken>> CallsAsync(Chat chat) =>
        [.. (await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/threads/{chat.ThreadId}/messages"))
            .Items().SelectMany(m => m.Prop("blocks").Items()).Where(b => b.Prop("type").Str() == "tool_call")];

    [Fact]
    public async Task The_bot_runs_a_command_and_writes_and_reads_a_file_on_its_own_computer()
    {
        var chat = await NewChatAsync();
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index switch
        {
            0 => FakeModel.ToolCall("shell", new() { ["command"] = "uname -a" }),
            1 => FakeModel.ToolCall("write_file", new() { ["path"] = "hello.txt", ["content"] = "hello" }, "call-2"),
            2 => FakeModel.ToolCall("read_file", new() { ["path"] = "hello.txt" }, "call-3"),
            3 => FakeModel.ToolCall("list_files", new(), "call-4"),
            _ => FakeModel.Text("Done."),
        };

        await SendAndWaitAsync(chat, "Run uname and write hello.txt.");

        var calls = await CallsAsync(chat);
        Assert.Equal(["done", "done", "done", "done"], calls.Select(c => c.Prop("status").Str()));
        Assert.Contains("Linux fake", calls[0].Prop("result").Str(), StringComparison.Ordinal);
        Assert.Contains("[exit code 0]", calls[0].Prop("result").Str(), StringComparison.Ordinal);
        Assert.Equal("hello", calls[2].Prop("result").Str());
        Assert.Contains("hello.txt (5 bytes)", calls[3].Prop("result").Str(), StringComparison.Ordinal);

        // One private computer was made for the bot. It has a name that shows the bot, and every call used the same one.
        var specs = api.Sandbox.Ensured;
        Assert.Equal(4, specs.Count);
        Assert.Single(specs.Select(s => s.ComputerId).Distinct());
        Assert.Matches("^autobots-helper-bot(-[0-9]+)?$", specs[0].Name);
        Assert.Equal("private", specs[0].Scope);
        Assert.Equal(Guid.Parse(chat.BotId), specs[0].BotId);
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var computer = await db.Computers.SingleAsync(c => c.Id == specs[0].ComputerId);
        Assert.Equal("fake", computer.Kind);
        Assert.Equal("running", computer.State);
        Assert.Equal(specs[0].Name, computer.ExternalId);
        Assert.Equal(computer.Id, (await db.Bots.SingleAsync(b => b.Id == Guid.Parse(chat.BotId))).ComputerId);
    }

    [Fact]
    public async Task A_new_bot_chooses_an_image_by_its_name_and_keeps_it()
    {
        api.Sandbox.Reset();
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = (await client.GetTokenAsync("/api/spaces")).Items().First().Prop("id").Str()!;
        var path = $"/api/spaces/{spaceId}/bots";
        var images = (await client.GetTokenAsync($"/api/spaces/{spaceId}/computers/settings")).Prop("images").Items().ToList();
        Assert.Equal(["computer", "computer-basic"], images.Select(i => i.Prop("name").Str()));
        var basic = images[1].Prop("reference").Str()!;

        var unknown = await client.PostJsonAsync(path, new { name = "Helper", usesComputer = true, computerImage = "registry.test/other:latest" });
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, unknown.StatusCode);

        var created = await client.PostJsonAsync(path, new { name = "Helper", usesComputer = true, computerImage = basic });
        var botId = (await created.Content.ReadTokenAsync()).Prop("id").Str();
        (await client.PostAsync($"{path}/{botId}/computer/start", null)).EnsureSuccessStatusCode();
        Assert.Equal(basic, api.Sandbox.Ensured.Single().Image);

        var changed = await client.PutJsonAsync($"{path}/{botId}", new { name = "Helper", computerImage = images[0].Prop("reference").Str() });
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, changed.StatusCode);
        var saved = await (await client.PutJsonAsync($"{path}/{botId}", new { name = "Renamed" })).Content.ReadTokenAsync();
        Assert.Equal(basic, saved.Prop("computerImage").Str());
    }

    [Fact]
    public async Task A_failed_command_gives_the_exit_code_and_the_error_to_the_model()
    {
        var chat = await NewChatAsync();
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index == 0
            ? FakeModel.ToolCall("shell", new() { ["command"] = "fail" })
            : FakeModel.Text("Failed.");

        await SendAndWaitAsync(chat, "Run it.");

        var result = (await CallsAsync(chat)).Single().Prop("result").Str()!;
        Assert.Contains("it failed", result, StringComparison.Ordinal);
        Assert.Contains("[exit code 3]", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_shell_command_goes_to_the_computer_console_log_with_the_traceparent()
    {
        var chat = await NewChatAsync();
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index == 0
            ? FakeModel.ToolCall("shell", new() { ["command"] = "echo hi" })
            : FakeModel.Text("Ok.");

        await SendAndWaitAsync(chat, "Run it.");

        // The command carries a log line, so the console log of the container shows it.
        var script = api.Sandbox.Commands.Single()[^1];
        Assert.Contains("/proc/1/fd/1", script, StringComparison.Ordinal);
        Assert.Contains("echo hi", script, StringComparison.Ordinal);
        // The container can join the trace of the tool call.
        Assert.True(api.Sandbox.LastEnvironment.ContainsKey("TRACEPARENT"));
        // The bot has no screen, so the shell command does not set a display.
        Assert.False(api.Sandbox.LastEnvironment.ContainsKey("DISPLAY"));
    }

    [Fact]
    public async Task A_shell_command_opens_windows_on_the_screen_of_the_bot()
    {
        var chat = await NewChatAsync();
        // The bot has a screen. The fake gives the first screen display :2.
        await api.Sandbox.EnsureScreenAsync("any", Guid.Parse(chat.BotId), CancellationToken.None);
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index == 0
            ? FakeModel.ToolCall("shell", new() { ["command"] = "echo hi" })
            : FakeModel.Text("Ok.");

        await SendAndWaitAsync(chat, "Run it.");

        Assert.Equal(":2", api.Sandbox.LastEnvironment["DISPLAY"]);
    }

    [Fact]
    public async Task A_bot_secret_reaches_the_shell_as_a_variable_and_its_value_is_hidden()
    {
        var chat = await NewChatAsync();
        var put = await chat.Client.PutJsonAsync($"/api/spaces/{chat.SpaceId}/bots/{chat.BotId}/secrets/GITHUB_TOKEN", new { value = "ghp_example_value" });
        Assert.Equal(System.Net.HttpStatusCode.OK, put.StatusCode);

        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index switch
        {
            0 => FakeModel.ToolCall("shell", new() { ["command"] = "echo ghp_example_value" }),
            _ => FakeModel.Text("Done."),
        };

        await SendAndWaitAsync(chat, "Run it.");

        // The secret reaches the command as an environment variable, but never in the result text.
        Assert.Equal("ghp_example_value", api.Sandbox.LastEnvironment["GITHUB_TOKEN"]);
        var result = (await CallsAsync(chat)).Single().Prop("result").Str()!;
        Assert.Contains("[redacted]", result, StringComparison.Ordinal);
        Assert.DoesNotContain("ghp_example_value", result, StringComparison.Ordinal);

        // The first system message names the variable, but not its value.
        var intro = api.Model.Calls[0].Messages[0].Text;
        Assert.Contains("GITHUB_TOKEN", intro, StringComparison.Ordinal);
        Assert.DoesNotContain("ghp_example_value", intro, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_shell_command_can_start_in_another_folder()
    {
        var chat = await NewChatAsync();
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index == 0
            ? FakeModel.ToolCall("shell", new() { ["command"] = "echo hi", ["cwd"] = "~/projects/demo" })
            : FakeModel.Text("Done.");

        await SendAndWaitAsync(chat, "Run it.");

        var call = (await CallsAsync(chat)).Single();
        Assert.Equal("done", call.Prop("status").Str());
        Assert.Contains("hi", call.Prop("result").Str(), StringComparison.Ordinal);
        // The folder is the last item of the argv, so the test checks it there.
        var command = api.Sandbox.Commands.Single(c => c[0] == "timeout");
        Assert.Equal("projects/demo", command[^1]);
    }

    [Fact]
    public async Task A_missing_file_is_an_error_that_the_model_can_read()
    {
        var chat = await NewChatAsync();
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index == 0
            ? FakeModel.ToolCall("read_file", new() { ["path"] = "nothing.txt" })
            : FakeModel.Text("Missing.");

        await SendAndWaitAsync(chat, "Read it.");

        var call = (await CallsAsync(chat)).Single();
        Assert.Equal("error", call.Prop("status").Str());
        Assert.Contains("No such file", call.Prop("result").Str(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_long_file_is_read_in_ranges_of_lines()
    {
        var chat = await NewChatAsync();
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index switch
        {
            0 => FakeModel.ToolCall("write_file", new() { ["path"] = "five.txt", ["content"] = "one\ntwo\nthree\nfour\nfive\n" }),
            1 => FakeModel.ToolCall("read_file", new() { ["path"] = "five.txt", ["offset"] = 2, ["limit"] = 2 }, "call-2"),
            _ => FakeModel.Text("Done."),
        };

        await SendAndWaitAsync(chat, "Write five.txt and read lines 2 to 3.");

        var calls = await CallsAsync(chat);
        Assert.Equal("two\nthree\n[Lines 2-3 of 5. To read more, call read_file with offset 4.]", calls[1].Prop("result").Str());
    }

    [Fact]
    public async Task A_later_chat_uses_the_same_computer_and_the_idle_stop_keeps_it_for_the_next_use()
    {
        var chat = await NewChatAsync();
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index == 0
            ? FakeModel.ToolCall("shell", new() { ["command"] = "echo one" })
            : FakeModel.Text("Ok.");
        await SendAndWaitAsync(chat, "First.");
        var computerId = api.Sandbox.Ensured.Single().ComputerId;

        // The computer was not used for a long time, so the idle stop stops it.
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
            await db.Computers.Where(c => c.Id == computerId).ExecuteUpdateAsync(s => s.SetProperty(c => c.LastUsedAt, DateTimeOffset.UtcNow.AddHours(-2)));
            var stopped = await Stopper().StopIdleAsync(CancellationToken.None);
            Assert.True(stopped >= 1);
            Assert.Contains(api.Sandbox.Ensured.Single().Name, api.Sandbox.Stopped);
            Assert.Equal("stopped", (await db.Computers.AsNoTracking().SingleAsync(c => c.Id == computerId)).State);
            // A computer that was just used is not stopped.
            Assert.Equal(0, await Stopper().StopIdleAsync(CancellationToken.None));
        }

        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index == 0
            ? FakeModel.ToolCall("shell", new() { ["command"] = "echo two" })
            : FakeModel.Text("Ok.");
        await SendAndWaitAsync(chat, "Second.");

        Assert.Equal(2, api.Sandbox.Ensured.Count);
        Assert.Equal(computerId, api.Sandbox.Ensured[1].ComputerId);
        await using var check = api.Services.CreateAsyncScope();
        Assert.Equal("running", (await check.ServiceProvider.GetRequiredService<AutobotsDbContext>().Computers.AsNoTracking().SingleAsync(c => c.Id == computerId)).State);
    }

    [Fact]
    public async Task A_member_starts_and_stops_the_computer_of_a_bot()
    {
        var chat = await NewChatAsync();
        var path = $"/api/spaces/{chat.SpaceId}/bots/{chat.BotId}/computer";
        Assert.False((await chat.Client.GetTokenAsync(path)).Prop("running").Bool());

        var started = await chat.Client.PostAsync($"{path}/start", null);
        Assert.True((await started.Content.ReadTokenAsync()).Prop("running").Bool());
        Assert.True((await chat.Client.GetTokenAsync(path)).Prop("running").Bool());
        var name = api.Sandbox.Ensured.Single().Name;

        var stopped = await chat.Client.PostAsync($"{path}/stop", null);
        Assert.False((await stopped.Content.ReadTokenAsync()).Prop("running").Bool());
        Assert.False((await chat.Client.GetTokenAsync(path)).Prop("running").Bool());
        Assert.Equal([name], api.Sandbox.Stopped);
        var bot = (await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/bots")).Items().Single(b => b.Prop("id").Str() == chat.BotId);
        Assert.False(bot.Prop("computerRunning").Bool());

        // A second stop does nothing.
        await chat.Client.PostAsync($"{path}/stop", null);
        Assert.Single(api.Sandbox.Stopped);
    }

    /// <summary>The idle stop runs in the worker, so the test builds it from the services of the api.</summary>
    private ComputerIdleStopper Stopper() => new(
        api.Services.GetRequiredService<IServiceScopeFactory>(),
        api.Services.GetRequiredService<SandboxHost>(),
        new ComputerOptions { IdleTimeout = TimeSpan.FromMinutes(15) },
        NullLogger<ComputerIdleStopper>.Instance);

    [Fact]
    public async Task Two_bots_with_the_same_name_get_computers_with_different_names()
    {
        var first = await NewChatAsync("Twin Bot");
        var second = await NewChatAsync("Twin Bot");

        foreach (var chat in new[] { first, second })
        {
            api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index == 0
                ? FakeModel.ToolCall("shell", new() { ["command"] = "echo hi" })
                : FakeModel.Text("Ok.");
            await SendAndWaitAsync(chat, "Run it.");
        }

        Assert.Equal(["autobots-twin-bot", "autobots-twin-bot-2"], api.Sandbox.Ensured.Select(s => s.Name).Order());
    }

    [Fact]
    public async Task A_new_bot_gets_its_computer_at_once()
    {
        api.Sandbox.Reset();
        var options = api.Services.GetRequiredService<ComputerOptions>();
        options.StartOnCreate = true;
        try
        {
            var (client, _, _) = await TestAccounts.SignUpAsync(api);
            var spaceId = (await client.GetTokenAsync("/api/spaces")).Items().First().Prop("id").Str()!;
            var bot = await client.PostJsonAsync($"/api/spaces/{spaceId}/bots", new { name = "Eager Bot", usesComputer = true });
            var botId = Guid.Parse((await bot.Content.ReadTokenAsync()).Prop("id").Str()!);

            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!api.Sandbox.Ensured.Any(s => s.BotId == botId))
            {
                await Task.Delay(20, limit.Token);
            }
        }
        finally
        {
            options.StartOnCreate = false;
        }
    }

    [Fact]
    public async Task A_bot_without_a_computer_gets_no_computer_tools_and_cannot_open_one()
    {
        var chat = await NewChatAsync();
        await chat.Client.PutJsonAsync($"/api/spaces/{chat.SpaceId}/bots/{chat.BotId}", new { name = "Helper Bot", usesComputer = false });
        var botId = Guid.Parse(chat.BotId);
        await using var scope = api.Services.CreateAsyncScope();

        var registry = scope.ServiceProvider.GetRequiredService<ToolRegistry>();
        Assert.Contains(await registry.ForBotAsync(botId, true, false, default), t => t is ShellTool);
        Assert.DoesNotContain(await registry.ForBotAsync(botId, false, false, default), t => t is IComputerTool);

        var refusal = await Assert.ThrowsAsync<ToolInputException>(() => scope.ServiceProvider.GetRequiredService<ComputerService>().OpenAsync(botId, default));
        Assert.Equal("This bot has no computer.", refusal.Message);
        Assert.Empty(api.Sandbox.Ensured);
    }

    [Fact]
    public async Task The_tools_are_off_when_the_host_has_no_provider()
    {
        Assert.False(new ShellTool(new SandboxHost(null), NullLogger<ShellTool>.Instance).IsAvailable);
        Assert.True(new ShellTool(new SandboxHost(new FakeSandbox()), NullLogger<ShellTool>.Instance).IsAvailable);
        await Task.CompletedTask;
    }

    [Theory]
    [InlineData("Helper Bot", "helper-bot")]
    [InlineData("  ***  ", "bot")]
    [InlineData("Ünï Tëst 42", "n-t-st-42")]
    public void A_bot_name_becomes_a_resource_name(string name, string slug) => Assert.Equal(slug, ComputerService.Slug(name));
}
