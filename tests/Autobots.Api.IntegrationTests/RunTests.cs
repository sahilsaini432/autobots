using System.Net;
using System.Net.Http.Json;
using Autobots.Serialization;
using Newtonsoft.Json.Linq;
using Autobots.Agent;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Autobots.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Autobots.Api.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public sealed class RunTests(ApiFixture api)
{
    private sealed record Chat(HttpClient Client, string SpaceId, Guid ThreadId);

    private async Task<Chat> NewChatAsync()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = (await client.GetTokenAsync("/api/spaces")).Items().First().Prop("id").Str()!;
        var bot = await client.PostJsonAsync($"/api/spaces/{spaceId}/bots", new { name = "Helper", instructions = "Be brief.", color = "blue" });
        var botId = (await bot.Content.ReadTokenAsync()).Prop("id").Str();
        var thread = await client.PostJsonAsync($"/api/spaces/{spaceId}/threads", new { botId });
        var threadId = (await thread.Content.ReadTokenAsync()).Prop("id").Str()!;
        return new Chat(client, spaceId, Guid.Parse(threadId));
    }

    private static async Task SendAsync(Chat chat, string text)
    {
        var response = await chat.Client.PostJsonAsync($"/api/spaces/{chat.SpaceId}/threads/{chat.ThreadId}/messages", new { text });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task<JToken> MessagesAsync(Chat chat) =>
        await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/threads/{chat.ThreadId}/messages");

    private static async Task<string> RunStatusAsync(Chat chat) =>
        (await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/threads/{chat.ThreadId}/run")).Prop("status").Str()!;

    private static string TextOf(JToken? message) => message!.Prop("blocks").At(0).Prop("text").Str()!;

    private static bool IsPartial(JToken? message) => message!.Prop("blocks").At(0)["partial"]?.Value<bool>() == true;

    private AsyncServiceScope Scope() => api.Services.CreateAsyncScope();

    private static AutobotsDbContext Db(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();

    private RunExecutor NewExecutor(FakeModel model, RunOptions? options = null) =>
        new(api.Services.GetRequiredService<IServiceScopeFactory>(), model, options ?? SlowHeartbeat(), NullLogger<RunExecutor>.Instance);

    /// <summary>No heartbeat in a test, so a lease changes only when the test changes it.</summary>
    private static RunOptions SlowHeartbeat()
    {
        var options = ApiFixture.FastRuns();
        options.HeartbeatInterval = TimeSpan.FromHours(1);
        return options;
    }

    /// <summary>Adds a user message and a run with its backup job, as the API does, without starting the run.</summary>
    private async Task<Guid> SeedRunAsync(Chat chat, string text = "Hi")
    {
        await using var scope = Scope();
        var db = Db(scope);
        var thread = await db.Threads.SingleAsync(t => t.Id == chat.ThreadId);
        Guid? runId = null;
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            db.Messages.Add(new Message { ThreadId = thread.Id, Seq = thread.NextMessageSeq++, Role = "user", Blocks = [new JObject { ["type"] = "text", ["text"] = text }] });
            await db.SaveChangesAsync();
            runId = await RunDispatch.AttachAsync(db, thread, SlowHeartbeat(), CancellationToken.None);
            await transaction.CommitAsync();
        });
        return runId ?? throw new InvalidOperationException("No run was made.");
    }

    private async Task ExpireLeaseAsync(Guid runId)
    {
        await using var scope = Scope();
        var key = RunExecutor.LeaseKey(runId);
        await Db(scope).Database.ExecuteSqlAsync($"UPDATE leases SET expires_at = clock_timestamp() - interval '1 second' WHERE key = {key}");
    }

    [Fact]
    public async Task A_message_to_a_bot_streams_a_reply_into_the_chat()
    {
        var chat = await NewChatAsync();
        var started = new TaskCompletionSource();
        var gate = new TaskCompletionSource();
        api.Model.Use(_ => StreamAsync());
        async IAsyncEnumerable<string> StreamAsync()
        {
            yield return "Hel";
            yield return "lo";
            started.TrySetResult();
            await gate.Task;
            yield return " there.";
        }

        await SendAsync(chat, "Say hello");
        await started.Task;

        // Midway: the partial reply is stored, the run is running and the backup job is not due yet.
        var midway = await MessagesAsync(chat);
        Assert.Equal(2, midway.Items().Count());
        Assert.Equal("Hello", TextOf(midway.At(1)));
        Assert.True(IsPartial(midway.At(1)));
        Assert.Equal("bot", midway.At(1).Prop("role").Str());
        Assert.Equal("running", await RunStatusAsync(chat));
        await using (var scope = Scope())
        {
            var job = await Db(scope).RunJobs.SingleAsync(j => Db(scope).Runs.Any(r => r.Id == j.RunId && r.ThreadId == chat.ThreadId));
            Assert.True(job.RunAt > DateTimeOffset.UtcNow.AddMinutes(9));
        }

        gate.SetResult();
        await api.Services.GetRequiredService<RunHost>().WhenIdleAsync();

        var done = await MessagesAsync(chat);
        Assert.Equal(2, done.Items().Count());
        Assert.Equal("Hello there.", TextOf(done[1]));
        Assert.False(IsPartial(done[1]));
        Assert.Equal("completed", await RunStatusAsync(chat));
        await using var after = Scope();
        Assert.False(await Db(after).RunJobs.AnyAsync(j => Db(after).Runs.Any(r => r.Id == j.RunId && r.ThreadId == chat.ThreadId)));

        // The model got the bot identity and the user message.
        var sent = api.Model.Calls.Single().Messages;
        Assert.Contains("Helper", sent[0].Text);
        Assert.Contains("Be brief.", sent[0].Text);
        Assert.Equal("Say hello", sent[1].Text);
    }

    [Fact]
    public async Task A_chat_without_a_name_gets_one_after_the_first_reply()
    {
        var chat = await NewChatAsync();
        api.Model.Use(_ => FakeModel.Tokens("Sure."));

        await SendAsync(chat, "Plan my trip");
        await api.Services.GetRequiredService<RunHost>().WhenIdleAsync();

        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        Assert.Equal("A short chat name", (await db.Threads.SingleAsync(t => t.Id == chat.ThreadId, TestContext.Current.CancellationToken)).Title);
    }

    [Fact]
    public async Task A_message_sent_during_a_run_steers_that_run()
    {
        var chat = await NewChatAsync();
        var started = new TaskCompletionSource();
        var gate = new TaskCompletionSource();
        api.Model.Use(call => call.Index == 0 ? FirstAsync() : FakeModel.Tokens("Second reply."));
        async IAsyncEnumerable<string> FirstAsync()
        {
            yield return "First";
            started.TrySetResult();
            await gate.Task;
            yield return " reply.";
        }

        await SendAsync(chat, "one");
        await started.Task;
        await SendAsync(chat, "two, a correction");
        gate.SetResult();
        await api.Services.GetRequiredService<RunHost>().WhenIdleAsync();

        var calls = api.Model.Calls;
        Assert.Equal(2, calls.Count);
        Assert.DoesNotContain(calls[0].Messages, m => m.Text.Contains("correction", StringComparison.Ordinal));
        Assert.Contains(calls[1].Messages, m => m.Text == "two, a correction");
        Assert.Contains(calls[1].Messages, m => m.Role == Microsoft.Extensions.AI.ChatRole.Assistant && m.Text == "First reply.");

        var messages = await MessagesAsync(chat);
        Assert.Equal(["one", "First reply.", "two, a correction", "Second reply."], messages.Items().Select(TextOf));
        await using var scope = Scope();
        Assert.Equal(1, await Db(scope).Runs.CountAsync(r => r.ThreadId == chat.ThreadId));
        Assert.Equal("completed", await RunStatusAsync(chat));
    }

    [Fact]
    public async Task Stop_ends_a_run_and_keeps_the_text_so_far()
    {
        var chat = await NewChatAsync();
        var started = new TaskCompletionSource();
        api.Model.Use(call => BlockAsync(call));
        async IAsyncEnumerable<string> BlockAsync(FakeCall call)
        {
            yield return "Part";
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, call.Cancellation);
            yield return "never";
        }

        await SendAsync(chat, "go");
        await started.Task;
        var stop = await chat.Client.PostAsync($"/api/spaces/{chat.SpaceId}/threads/{chat.ThreadId}/run/stop", null);
        Assert.Equal(HttpStatusCode.NoContent, stop.StatusCode);
        await api.Services.GetRequiredService<RunHost>().WhenIdleAsync();

        Assert.Equal("cancelled", await RunStatusAsync(chat));
        var reply = (await MessagesAsync(chat))[1];
        Assert.Equal("Part", TextOf(reply));
        Assert.False(IsPartial(reply));
        await using var scope = Scope();
        Assert.False(await Db(scope).RunJobs.AnyAsync(j => Db(scope).Runs.Any(r => r.Id == j.RunId && r.ThreadId == chat.ThreadId)));
    }

    [Fact]
    public async Task A_clean_failure_moves_the_backup_job_to_now_and_the_third_failure_ends_the_run()
    {
        var chat = await NewChatAsync();
        var runId = await SeedRunAsync(chat);
        await using (var scope = Scope())
        {
            Assert.True((await Db(scope).RunJobs.SingleAsync(j => j.RunId == runId)).RunAt > DateTimeOffset.UtcNow.AddMinutes(9));
        }

        var model = new FakeModel().Use(_ => throw new InvalidOperationException("boom"));
        var executor = NewExecutor(model);
        Assert.Equal(RunOutcome.Retry, await executor.ExecuteAsync(runId));
        await using (var scope = Scope())
        {
            var job = await Db(scope).RunJobs.SingleAsync(j => j.RunId == runId);
            Assert.True(job.RunAt <= DateTimeOffset.UtcNow);
            Assert.Equal(1, job.Attempts);
            Assert.Equal("queued", (await Db(scope).Runs.SingleAsync(r => r.Id == runId)).Status);
        }

        Assert.Equal(RunOutcome.Retry, await executor.ExecuteAsync(runId));
        Assert.Equal(RunOutcome.Failed, await executor.ExecuteAsync(runId));
        await using var after = Scope();
        var run = await Db(after).Runs.SingleAsync(r => r.Id == runId);
        Assert.Equal("failed", run.Status);
        Assert.Equal("boom", run.Error);
        Assert.False(await Db(after).RunJobs.AnyAsync(j => j.RunId == runId));
        Assert.Equal("failed", await RunStatusAsync(chat));
    }

    [Fact]
    public async Task A_failed_attempt_then_a_good_one_completes_and_deletes_the_job()
    {
        var chat = await NewChatAsync();
        var runId = await SeedRunAsync(chat);
        var model = new FakeModel().Use(call => call.Index == 0 ? throw new InvalidOperationException("boom") : FakeModel.Tokens("Fine."));
        var executor = NewExecutor(model);

        Assert.Equal(RunOutcome.Retry, await executor.ExecuteAsync(runId));
        Assert.Equal(RunOutcome.Completed, await executor.ExecuteAsync(runId));

        await using var scope = Scope();
        Assert.False(await Db(scope).RunJobs.AnyAsync(j => j.RunId == runId));
        Assert.Equal("Fine.", TextOf((await MessagesAsync(chat))[1]));
    }

    [Fact]
    public async Task A_second_runner_takes_an_expired_lease_and_the_first_cannot_write_after_the_fence_moved()
    {
        var chat = await NewChatAsync();
        var runId = await SeedRunAsync(chat);
        var started = new TaskCompletionSource();
        var gate = new TaskCompletionSource();
        var first = new FakeModel().Use(_ => StaleAsync());
        async IAsyncEnumerable<string> StaleAsync()
        {
            yield return "Hello";
            yield return " world";
            started.TrySetResult();
            await gate.Task;
            yield return " STALE";
        }

        var firstRun = NewExecutor(first).ExecuteAsync(runId);
        await started.Task;
        Assert.Equal(RunOutcome.Skipped, await NewExecutor(new FakeModel()).ExecuteAsync(runId));

        await ExpireLeaseAsync(runId);
        var second = new FakeModel().Use(_ => FakeModel.Tokens(" again."));
        Assert.Equal(RunOutcome.Completed, await NewExecutor(second).ExecuteAsync(runId));

        // The second runner continued the partial reply. It saw the reply so far and the request to go on.
        var seen = second.Calls.Single().Messages;
        Assert.Equal("Hello world", seen[^2].Text);
        Assert.Equal(Microsoft.Extensions.AI.ChatRole.Assistant, seen[^2].Role);
        Assert.Equal(ReplyPrompts.ContinueReply, seen[^1].Text);

        gate.SetResult();
        Assert.Equal(RunOutcome.LeaseLost, await firstRun);
        var reply = (await MessagesAsync(chat))[1];
        Assert.Equal("Hello world again.", TextOf(reply));
        Assert.False(IsPartial(reply));
        Assert.Equal(2, (await MessagesAsync(chat)).Items().Count());
    }

    [Fact]
    public async Task The_sweep_wakes_a_run_with_an_expired_lease_and_leaves_a_live_run_alone()
    {
        var chat = await NewChatAsync();
        var runId = await SeedRunAsync(chat);
        var started = new TaskCompletionSource();
        var gate = new TaskCompletionSource();
        var dead = new FakeModel().Use(_ => DeadAsync());
        async IAsyncEnumerable<string> DeadAsync()
        {
            yield return "Part";
            started.TrySetResult();
            await gate.Task;
            yield return " late";
        }

        var deadRun = NewExecutor(dead).ExecuteAsync(runId);
        await started.Task;

        var worker = new FakeModel().Use(_ => FakeModel.Tokens(" done."));
        var host = new RunHost(NewExecutor(worker), NullLogger<RunHost>.Instance);
        var sweeper = new RunSweeper(api.Services.GetRequiredService<IServiceScopeFactory>(), host, SlowHeartbeat(), NullLogger<RunSweeper>.Instance);
        Assert.DoesNotContain(runId, await sweeper.SweepOnceAsync(CancellationToken.None));

        await ExpireLeaseAsync(runId);
        Assert.Contains(runId, await sweeper.SweepOnceAsync(CancellationToken.None));
        await host.WhenIdleAsync();

        Assert.Equal("completed", await RunStatusAsync(chat));
        gate.SetResult();
        Assert.Equal(RunOutcome.LeaseLost, await deadRun);
        Assert.Equal("Part done.", TextOf((await MessagesAsync(chat))[1]));
    }

    [Fact]
    public async Task A_stopping_process_hands_its_run_over_and_the_next_process_completes_it()
    {
        var chat = await NewChatAsync();
        var runId = await SeedRunAsync(chat);
        var started = new TaskCompletionSource();
        var leaving = new FakeModel().Use(call => LeaveAsync(call));
        async IAsyncEnumerable<string> LeaveAsync(FakeCall call)
        {
            yield return "Half";
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, call.Cancellation);
            yield return "never";
        }

        var host = new RunHost(NewExecutor(leaving), NullLogger<RunHost>.Instance);
        host.Wake(runId);
        await started.Task;
        await host.StopAsync(CancellationToken.None);

        await using (var scope = Scope())
        {
            var db = Db(scope);
            var run = await db.Runs.SingleAsync(r => r.Id == runId);
            Assert.Equal("queued", run.Status);
            Assert.True((await db.RunJobs.SingleAsync(j => j.RunId == runId)).RunAt <= DateTimeOffset.UtcNow);
            var lease = await db.Leases.AsNoTracking().SingleAsync(l => l.Key == RunExecutor.LeaseKey(runId));
            Assert.True(lease.ExpiresAt <= DateTimeOffset.UtcNow);
        }

        Assert.True(IsPartial((await MessagesAsync(chat))[1]));

        // A stopped host starts nothing new. The next process takes the run.
        host.Wake(runId);
        Assert.Equal("queued", await RunStatusAsync(chat));

        var next = new FakeModel().Use(_ => FakeModel.Tokens(" and half."));
        Assert.Equal(RunOutcome.Completed, await NewExecutor(next).ExecuteAsync(runId));
        var reply = (await MessagesAsync(chat))[1];
        Assert.Equal("Half and half.", TextOf(reply));
        Assert.False(IsPartial(reply));
        Assert.Equal("completed", await RunStatusAsync(chat));
    }

    [Fact]
    public async Task A_run_without_a_main_model_fails_with_a_message_the_user_can_act_on()
    {
        var chat = await NewChatAsync();
        var runId = await SeedRunAsync(chat);
        var real = new ModelChatClientFactory(api.Services.GetRequiredService<IServiceScopeFactory>(), api.Services.GetRequiredService<ModelProviders>());
        var executor = new RunExecutor(api.Services.GetRequiredService<IServiceScopeFactory>(), real, SlowHeartbeat(), NullLogger<RunExecutor>.Instance);

        Assert.Equal(RunOutcome.Failed, await executor.ExecuteAsync(runId));

        var state = await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/threads/{chat.ThreadId}/run");
        Assert.Equal("failed", state.Prop("status").Str());
        Assert.Contains("main role", state.Prop("error").Str(), StringComparison.Ordinal);
    }
}
