using System.Net;
using Autobots.Agent;
using Autobots.Agent.Routines;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Autobots.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;

namespace Autobots.Api.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public sealed class RoutineTests(ApiFixture api)
{
    private sealed record Setup(HttpClient Client, string SpaceId, string BotId)
    {
        public string Url => $"/api/spaces/{SpaceId}/routines";
    }

    private async Task<Setup> NewSetupAsync()
    {
        // The model is shared by all api tests. A plain reply keeps the script of an earlier test out of the routine run.
        api.Model.Use(_ => FakeModel.Tokens("It is noon."));
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = (await client.GetTokenAsync("/api/spaces")).Items().First().Prop("id").Str()!;
        var bot = await client.PostJsonAsync($"/api/spaces/{spaceId}/bots", new { name = "Helper", instructions = "Be brief.", color = "blue" });
        return new Setup(client, spaceId, (await bot.Content.ReadTokenAsync()).Prop("id").Str()!);
    }

    private static async Task<JToken> CreateAsync(Setup setup, string cron = "* * * * *")
    {
        var response = await setup.Client.PostJsonAsync(setup.Url, new { botId = setup.BotId, name = "Clock", prompt = "Say the time", cron });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.Content.ReadTokenAsync();
    }

    private RoutineScheduler NewScheduler() => new(
        api.Services.GetRequiredService<IServiceScopeFactory>(),
        api.Services.GetRequiredService<IRunWaker>(),
        ApiFixture.FastRuns(),
        NullLogger<RoutineScheduler>.Instance);

    /// <summary>Moves the next run of the routine into the past, so the scheduler sees it as due.</summary>
    private async Task MakeDueAsync(string routineId)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var id = Guid.Parse(routineId);
        await scope.ServiceProvider.GetRequiredService<AutobotsDbContext>().Routines.Where(r => r.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.NextRunAt, DateTimeOffset.UtcNow.AddSeconds(-1)));
    }

    private async Task<Routine> LoadAsync(string routineId)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var id = Guid.Parse(routineId);
        return await scope.ServiceProvider.GetRequiredService<AutobotsDbContext>().Routines.AsNoTracking().SingleAsync(r => r.Id == id);
    }

    private static async Task<JToken> MessagesAsync(Setup setup, string threadId) =>
        await setup.Client.GetTokenAsync($"/api/spaces/{setup.SpaceId}/threads/{threadId}/messages");

    [Fact]
    public async Task A_due_routine_posts_its_task_and_the_bot_replies_in_its_chat()
    {
        var setup = await NewSetupAsync();
        var routine = await CreateAsync(setup);
        var id = routine.Prop("id").Str()!;
        Assert.NotNull(routine.Prop("nextRunAt").Str());

        await MakeDueAsync(id);
        var scheduler = NewScheduler();
        Assert.Single(await scheduler.FireDueAsync(CancellationToken.None));
        await api.Services.GetRequiredService<RunHost>().WhenIdleAsync();

        var stored = await LoadAsync(id);
        var messages = await MessagesAsync(setup, stored.ThreadId!.Value.ToString());
        Assert.Equal(2, messages.Items().Count());
        Assert.Equal("Say the time", messages.At(0).Prop("blocks").At(0).Prop("text").Str());
        Assert.Equal("bot", messages.At(1).Prop("role").Str());
        Assert.True(stored.NextRunAt > DateTimeOffset.UtcNow);
        Assert.NotNull(stored.LastRunAt);

        // The routine is not due again, so a second pass adds nothing.
        Assert.Empty(await scheduler.FireDueAsync(CancellationToken.None));

        // The next due time uses the same chat.
        await MakeDueAsync(id);
        Assert.Single(await scheduler.FireDueAsync(CancellationToken.None));
        await api.Services.GetRequiredService<RunHost>().WhenIdleAsync();
        Assert.Equal(4, (await MessagesAsync(setup, stored.ThreadId.Value.ToString())).Items().Count());

        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        Assert.All(await db.Runs.Where(r => r.ThreadId == stored.ThreadId).ToListAsync(), r =>
        {
            Assert.Equal("routine", r.Trigger);
            Assert.Equal(stored.Id, r.RoutineId);
        });
    }

    [Fact]
    public async Task A_paused_routine_does_not_run_and_a_resumed_one_does_again()
    {
        var setup = await NewSetupAsync();
        var id = (await CreateAsync(setup)).Prop("id").Str()!;

        var paused = await setup.Client.PostAsync($"{setup.Url}/{id}/pause", null);
        Assert.True((await paused.Content.ReadTokenAsync()).Prop("paused").Bool());
        Assert.Null((await LoadAsync(id)).NextRunAt);
        Assert.Empty(await NewScheduler().FireDueAsync(CancellationToken.None));

        var resumed = await setup.Client.PostAsync($"{setup.Url}/{id}/resume", null);
        Assert.False((await resumed.Content.ReadTokenAsync()).Prop("paused").Bool());
        Assert.NotNull((await LoadAsync(id)).NextRunAt);
    }

    [Fact]
    public async Task A_routine_waits_while_its_chat_has_an_active_run()
    {
        var setup = await NewSetupAsync();
        var id = (await CreateAsync(setup)).Prop("id").Str()!;
        var gate = new TaskCompletionSource();
        api.Model.Use(_ => StreamAsync());
        async IAsyncEnumerable<string> StreamAsync()
        {
            await gate.Task;
            yield return "Done.";
        }

        await MakeDueAsync(id);
        var scheduler = NewScheduler();
        Assert.Single(await scheduler.FireDueAsync(CancellationToken.None));
        var threadId = (await LoadAsync(id)).ThreadId!.Value.ToString();

        // The first run is still active. The routine is due, but it adds no second message.
        await MakeDueAsync(id);
        Assert.Empty(await scheduler.FireDueAsync(CancellationToken.None));
        Assert.Single((await MessagesAsync(setup, threadId)).Items(), m => m.Prop("role").Str() == "user");

        gate.SetResult();
        await api.Services.GetRequiredService<RunHost>().WhenIdleAsync();
        Assert.Single(await scheduler.FireDueAsync(CancellationToken.None));
        await api.Services.GetRequiredService<RunHost>().WhenIdleAsync();
        Assert.Equal(2, (await MessagesAsync(setup, threadId)).Items().Count(m => m.Prop("role").Str() == "user"));
        api.Model.Use(_ => FakeModel.Tokens("Hello"));
    }

    [Fact]
    public async Task A_routine_can_be_listed_and_deleted_only_by_its_owner()
    {
        var setup = await NewSetupAsync();
        var id = (await CreateAsync(setup)).Prop("id").Str()!;
        Assert.Single((await setup.Client.GetTokenAsync(setup.Url)).Items());

        var (other, _, _) = await TestAccounts.SignUpAsync(api);
        var otherSpace = (await other.GetTokenAsync("/api/spaces")).Items().First().Prop("id").Str()!;
        Assert.Empty((await other.GetTokenAsync($"/api/spaces/{otherSpace}/routines")).Items());
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"/api/spaces/{otherSpace}/routines/{id}")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await setup.Client.DeleteAsync($"{setup.Url}/{id}")).StatusCode);
        Assert.Empty((await setup.Client.GetTokenAsync(setup.Url)).Items());
    }

    [Theory]
    [InlineData("every minute")]
    [InlineData("* * * *")]
    [InlineData("")]
    public async Task A_routine_with_a_bad_schedule_is_refused(string cron)
    {
        var setup = await NewSetupAsync();
        var response = await setup.Client.PostJsonAsync(setup.Url, new { botId = setup.BotId, name = "Clock", prompt = "Say the time", cron });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    // The build uses invariant globalization, so a Windows host knows only Windows zone names. Linux knows IANA names.
    public void The_schedule_uses_the_time_zone_of_the_account()
    {
        var next = RoutineSchedule.Next("0 8 * * *", OperatingSystem.IsWindows() ? "Tokyo Standard Time" : "Asia/Tokyo", new DateTimeOffset(2025, 12, 31, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal(new DateTimeOffset(2025, 12, 31, 23, 0, 0, TimeSpan.Zero), next);
        Assert.Equal(new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.Zero), RoutineSchedule.Next("0 8 * * *", "No/Such_Zone", new DateTimeOffset(2025, 12, 31, 9, 0, 0, TimeSpan.Zero)));
    }
}
