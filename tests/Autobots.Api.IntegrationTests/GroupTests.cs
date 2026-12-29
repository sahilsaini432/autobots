using System.Net;
using System.Net.Http.Json;
using Autobots.Serialization;
using Autobots.Agent;
using Autobots.Agent.Groups;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;

namespace Autobots.Api.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public sealed class GroupTests(ApiFixture api)
{
    private sealed record Setup(HttpClient Client, string SpaceId, Guid AccountId, Dictionary<string, Guid> Bots, Guid GroupId);

    private sealed record GroupChat(Setup Setup, Guid ThreadId);

    private static async Task<string> PersonalSpaceAsync(HttpClient client) =>
        (await client.GetTokenAsync("/api/spaces")).Items().First().Prop("id").Str()!;

    private static async Task<Guid> CreateBotAsync(HttpClient client, string spaceId, string name)
    {
        var response = await client.PostJsonAsync($"/api/spaces/{spaceId}/bots", new { name, instructions = "Be brief.", color = "blue" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return Guid.Parse((await response.Content.ReadTokenAsync()).Prop("id").Str()!);
    }

    private static async Task<JToken> CreateGroupAsync(HttpClient client, string spaceId, string name, Guid leadBotId, Guid[] botIds)
    {
        var response = await client.PostJsonAsync($"/api/spaces/{spaceId}/groups", new { name, leadBotId, botIds });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.Content.ReadTokenAsync();
    }

    private async Task<Setup> SetupAsync(string leadName, params string[] names)
    {
        var (client, _, accountId) = await TestAccounts.SignUpAsync(api);
        var spaceId = await PersonalSpaceAsync(client);
        var bots = new Dictionary<string, Guid>();
        foreach (var name in names)
        {
            bots[name] = await CreateBotAsync(client, spaceId, name);
        }

        var group = await CreateGroupAsync(client, spaceId, "Trio", bots[leadName], [.. bots.Values]);
        return new Setup(client, spaceId, Guid.Parse(accountId), bots, Guid.Parse(group.Prop("id").Str()!));
    }

    private static async Task<GroupChat> NewGroupChatAsync(Setup setup)
    {
        var response = await setup.Client.PostJsonAsync($"/api/spaces/{setup.SpaceId}/threads", new { groupId = setup.GroupId });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var thread = await response.Content.ReadTokenAsync();
        Assert.Equal(setup.GroupId.ToString(), thread.Prop("groupId").Str());
        return new GroupChat(setup, Guid.Parse(thread.Prop("id").Str()!));
    }

    private static async Task SendAsync(Setup setup, Guid threadId, string text)
    {
        var response = await setup.Client.PostJsonAsync($"/api/spaces/{setup.SpaceId}/threads/{threadId}/messages", new { text });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private AsyncServiceScope Scope() => api.Services.CreateAsyncScope();

    private static AutobotsDbContext Db(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();

    private async Task<List<Run>> RunsAsync(Guid threadId)
    {
        await using var scope = Scope();
        return await Db(scope).Runs.Where(r => r.ThreadId == threadId).OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).ToListAsync();
    }

    private async Task<Guid> SeedRunAsync(Guid threadId, Guid botId, string status, List<Guid>? askedBy = null, DateTimeOffset? createdAt = null)
    {
        await using var scope = Scope();
        var db = Db(scope);
        var thread = await db.Threads.SingleAsync(t => t.Id == threadId);
        var run = new Run
        {
            SpaceId = thread.SpaceId,
            BotId = botId,
            ThreadId = threadId,
            AccountId = thread.AccountId,
            Status = status,
            AskedBy = askedBy ?? [],
            CreatedAt = createdAt ?? DateTimeOffset.UtcNow,
        };
        db.Runs.Add(run);
        if (status == RunStatus.Running)
        {
            // A running run without a lease looks dead to RunSweeper, so the sweeper would start it again.
            // The lease keeps the seeded run from being started by the sweeper.
            db.Leases.Add(new Lease { Key = $"run:{run.Id}", Fence = 1, ExpiresAt = DateTimeOffset.UtcNow.AddHours(1) });
        }

        await db.SaveChangesAsync();
        return run.Id;
    }

    private async Task<IReadOnlyList<Guid>> CompleteAsync(Guid threadId, Guid runId, string text, RunOptions? options = null)
    {
        await using var scope = Scope();
        var db = Db(scope);
        IReadOnlyList<Guid> ids = [];
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM threads WHERE id = {threadId} FOR UPDATE").ToListAsync();
            var thread = await db.Threads.SingleAsync(t => t.Id == threadId);
            var run = await db.Runs.SingleAsync(r => r.Id == runId);
            run.Status = RunStatus.Completed;
            await db.SaveChangesAsync();
            ids = await GroupDispatch.FromCompletionAsync(db, thread, run, text, options ?? new RunOptions(), CancellationToken.None);
            await transaction.CommitAsync();
        });
        return ids;
    }

    private async Task<IReadOnlyList<Guid>> HandoffAsync(Guid threadId, Guid authorBotId, string text, RunOptions? options = null)
    {
        await using var scope = Scope();
        var db = Db(scope);
        IReadOnlyList<Guid> ids = [];
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM threads WHERE id = {threadId} FOR UPDATE").ToListAsync();
            var thread = await db.Threads.SingleAsync(t => t.Id == threadId);
            ids = await GroupDispatch.FromHandoffAsync(db, thread, authorBotId, text, options ?? new RunOptions(), CancellationToken.None);
            await transaction.CommitAsync();
        });
        return ids;
    }

    private async Task JoinAsync(string spaceId, string accountId)
    {
        await using var scope = Scope();
        Db(scope).SpaceMembers.Add(new SpaceMember { SpaceId = Guid.Parse(spaceId), AccountId = Guid.Parse(accountId), Role = "member" });
        await Db(scope).SaveChangesAsync();
    }

    [Fact]
    public async Task A_group_can_be_created_changed_and_deleted_and_only_an_admin_can_delete()
    {
        var setup = await SetupAsync("Beta", "Alpha", "Beta", "Gamma");
        var group = await setup.Client.GetTokenAsync($"/api/spaces/{setup.SpaceId}/groups/{setup.GroupId}");
        Assert.Equal("Trio", group.Prop("name").Str());
        Assert.Equal(setup.Bots["Beta"].ToString(), group.Prop("leadBotId").Str());
        Assert.Equal([setup.Bots["Alpha"].ToString(), setup.Bots["Beta"].ToString(), setup.Bots["Gamma"].ToString()], group.Prop("botIds").Items().Select(x => x.Str()));
        Assert.Single((await setup.Client.GetTokenAsync($"/api/spaces/{setup.SpaceId}/groups")).Items());

        var changed = await setup.Client.PutJsonAsync($"/api/spaces/{setup.SpaceId}/groups/{setup.GroupId}", new { name = "New Trio", leadBotId = setup.Bots["Alpha"], botIds = new[] { setup.Bots["Alpha"], setup.Bots["Beta"] } });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var updated = await changed.Content.ReadTokenAsync();
        Assert.Equal("New Trio", updated.Prop("name").Str());
        Assert.Equal(setup.Bots["Alpha"].ToString(), updated.Prop("leadBotId").Str());
        Assert.Equal([setup.Bots["Alpha"].ToString(), setup.Bots["Beta"].ToString()], updated.Prop("botIds").Items().Select(x => x.Str()));

        Assert.Equal(HttpStatusCode.NoContent, (await setup.Client.DeleteAsync($"/api/spaces/{setup.SpaceId}/groups/{setup.GroupId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await setup.Client.GetAsync($"/api/spaces/{setup.SpaceId}/groups/{setup.GroupId}")).StatusCode);
        Assert.Empty((await setup.Client.GetTokenAsync($"/api/spaces/{setup.SpaceId}/groups")).Items());

        var (owner, _, _) = await TestAccounts.SignUpAsync(api);
        var team = (await (await owner.PostJsonAsync("/api/spaces", new { name = "Team" })).Content.ReadTokenAsync()).Prop("id").Str()!;
        var alpha = await CreateBotAsync(owner, team, "Alpha");
        var beta = await CreateBotAsync(owner, team, "Beta");
        var teamGroup = await CreateGroupAsync(owner, team, "Team group", alpha, [alpha, beta]);
        var (mate, _, mateId) = await TestAccounts.SignUpAsync(api);
        await JoinAsync(team, mateId);
        Assert.Equal(HttpStatusCode.Forbidden, (await mate.DeleteAsync($"/api/spaces/{team}/groups/{teamGroup.Prop("id").Str()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/spaces/{team}/groups/{teamGroup.Prop("id").Str()}")).StatusCode);
    }

    [Fact]
    public async Task A_group_refuses_bad_input_once_per_rule()
    {
        var setup = await SetupAsync("Alpha", "Alpha", "Beta");
        var path = $"/api/spaces/{setup.SpaceId}/groups";
        var alpha = setup.Bots["Alpha"];
        var beta = setup.Bots["Beta"];

        Assert.Equal(HttpStatusCode.BadRequest, (await setup.Client.PostJsonAsync(path, new { name = " ", leadBotId = alpha, botIds = new[] { alpha, beta } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await setup.Client.PostJsonAsync(path, new { name = new string('x', 81), leadBotId = alpha, botIds = new[] { alpha, beta } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await setup.Client.PostJsonAsync(path, new { name = "One", leadBotId = alpha, botIds = new[] { alpha, alpha } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await setup.Client.PostJsonAsync(path, new { name = "Ghost", leadBotId = alpha, botIds = new[] { alpha, Guid.NewGuid() } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await setup.Client.PostJsonAsync(path, new { name = "No lead", leadBotId = (Guid?)null, botIds = new[] { alpha, beta } })).StatusCode);
        var gamma = await CreateBotAsync(setup.Client, setup.SpaceId, "Gamma");
        Assert.Equal(HttpStatusCode.BadRequest, (await setup.Client.PostJsonAsync(path, new { name = "Bad lead", leadBotId = gamma, botIds = new[] { alpha, beta } })).StatusCode);
        var conflict = await setup.Client.PostJsonAsync(path, new { name = "TRIO", leadBotId = alpha, botIds = new[] { alpha, beta } });
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("A group with this name exists.", (await conflict.Content.ReadTokenAsync()).Prop("error").Str());
    }

    [Fact]
    public async Task Tagged_matches_case_longest_first_and_boundaries()
    {
        var members = new[]
        {
            new GroupMember(Guid.NewGuid(), "Plan", ""),
            new GroupMember(Guid.NewGuid(), "Plan Checker", ""),
            new GroupMember(Guid.NewGuid(), "Coder", ""),
        };

        Assert.Equal(["Plan Checker"], GroupDispatch.Tagged("@plan checker please", members).Select(m => m.Name));
        Assert.Equal(["Plan Checker"], GroupDispatch.Tagged("@Plan Checker", members).Select(m => m.Name));
        Assert.Equal(["Plan"], GroupDispatch.Tagged("@PLAN now", members).Select(m => m.Name));
        Assert.Empty(GroupDispatch.Tagged("Write to plan@example.test", members));
        Assert.Empty(GroupDispatch.Tagged("x@Coder", members));
        Assert.Empty(GroupDispatch.Tagged("@Coder2", members));
        Assert.Equal(["Coder", "Plan"], GroupDispatch.Tagged("@Coder and @Plan", members).Select(m => m.Name));
        Assert.Equal(["Coder"], GroupDispatch.Tagged("Ask @Coder.", members).Select(m => m.Name));

        var dup1 = new GroupMember(Guid.NewGuid(), "Helper", "");
        var dup2 = new GroupMember(Guid.NewGuid(), "Helper", "");
        Assert.Equal(2, GroupDispatch.Tagged("@helper", [dup1, dup2]).Count);
    }

    [Fact]
    public async Task A_person_message_without_a_tag_starts_only_the_lead()
    {
        var setup = await SetupAsync("Planner", "Research", "Planner", "Coder");
        var chat = await NewGroupChatAsync(setup);
        api.Model.Use(_ => FakeModel.Tokens("Done."));

        await SendAsync(setup, chat.ThreadId, "Hello");
        await api.Services.GetRequiredService<RunHost>().WhenIdleAsync();

        var run = Assert.Single(await RunsAsync(chat.ThreadId));
        Assert.Equal(setup.Bots["Planner"], run.BotId);
        Assert.Equal("message", run.Trigger);
    }

    [Fact]
    public async Task A_person_message_with_a_tag_starts_only_the_tagged_bot()
    {
        var setup = await SetupAsync("Planner", "Research", "Planner", "Coder");
        var chat = await NewGroupChatAsync(setup);
        api.Model.Use(_ => FakeModel.Tokens("Done."));

        await SendAsync(setup, chat.ThreadId, "@Coder please");
        await api.Services.GetRequiredService<RunHost>().WhenIdleAsync();

        var run = Assert.Single(await RunsAsync(chat.ThreadId));
        Assert.Equal(setup.Bots["Coder"], run.BotId);
        Assert.Equal("message", run.Trigger);
    }

    [Fact]
    public async Task A_completion_without_a_tag_starts_the_asker_once_and_clears_its_claim()
    {
        var setup = await SetupAsync("Research", "Research", "Planner", "Coder");
        var chat = await NewGroupChatAsync(setup);
        var runId = await SeedRunAsync(chat.ThreadId, setup.Bots["Research"], "completed", [setup.Bots["Planner"]]);

        var ids = await CompleteAsync(chat.ThreadId, runId, "Done.");

        Assert.Single(ids);
        var runs = await RunsAsync(chat.ThreadId);
        Assert.Equal(2, runs.Count);
        Assert.Equal(setup.Bots["Planner"], runs[1].BotId);
        Assert.Equal("handoff", runs[1].Trigger);
        Assert.Empty(runs[1].AskedBy);
        Assert.Empty(runs[0].AskedBy);
    }

    [Fact]
    public async Task A_completion_with_a_tag_starts_the_tagged_bot_with_the_asker()
    {
        var setup = await SetupAsync("Research", "Research", "Planner", "Coder");
        var chat = await NewGroupChatAsync(setup);
        var runId = await SeedRunAsync(chat.ThreadId, setup.Bots["Research"], "completed", [setup.Bots["Planner"], setup.Bots["Coder"]]);

        var ids = await CompleteAsync(chat.ThreadId, runId, "@Coder do it");

        Assert.Single(ids);
        var runs = await RunsAsync(chat.ThreadId);
        Assert.Equal(setup.Bots["Coder"], runs[1].BotId);
        Assert.Contains(setup.Bots["Research"], runs[1].AskedBy);
        Assert.Equal([setup.Bots["Planner"]], runs[0].AskedBy);
    }

    [Fact]
    public async Task The_chain_A_B_C_B_A_goes_back_to_A()
    {
        var setup = await SetupAsync("Research", "Research", "Planner", "Coder");
        var chat = await NewGroupChatAsync(setup);
        var research = setup.Bots["Research"];
        var planner = setup.Bots["Planner"];
        var coder = setup.Bots["Coder"];
        var current = await SeedRunAsync(chat.ThreadId, research, "queued");

        var next = Assert.Single(await CompleteAsync(chat.ThreadId, current, "@Planner next"));
        Assert.Equal(planner, (await RunsAsync(chat.ThreadId)).Single(r => r.Id == next).BotId);

        next = Assert.Single(await CompleteAsync(chat.ThreadId, next, "@Coder next"));
        Assert.Equal(coder, (await RunsAsync(chat.ThreadId)).Single(r => r.Id == next).BotId);

        next = Assert.Single(await CompleteAsync(chat.ThreadId, next, "@Planner next"));
        Assert.Equal(planner, (await RunsAsync(chat.ThreadId)).Single(r => r.Id == next).BotId);

        next = Assert.Single(await CompleteAsync(chat.ThreadId, next, "@Research next"));
        Assert.Equal(research, (await RunsAsync(chat.ThreadId)).Single(r => r.Id == next).BotId);
    }

    [Fact]
    public async Task A_tag_for_a_bot_with_an_active_run_nudges_it_and_adds_no_run()
    {
        var setup = await SetupAsync("Research", "Research", "Planner", "Coder");
        var chat = await NewGroupChatAsync(setup);
        var activeId = await SeedRunAsync(chat.ThreadId, setup.Bots["Coder"], "running");
        var completedId = await SeedRunAsync(chat.ThreadId, setup.Bots["Research"], "queued");

        var ids = await CompleteAsync(chat.ThreadId, completedId, "@Coder hurry");

        Assert.Empty(ids);
        var active = (await RunsAsync(chat.ThreadId)).Single(r => r.Id == activeId);
        Assert.True(active.Nudged);
        Assert.Contains(setup.Bots["Research"], active.AskedBy);
    }

    [Fact]
    public async Task The_reply_limit_adds_one_system_message_and_no_run()
    {
        var setup = await SetupAsync("Research", "Research", "Planner", "Coder");
        var chat = await NewGroupChatAsync(setup);
        await using (var scope = Scope())
        {
            var db = Db(scope);
            var thread = await db.Threads.SingleAsync(t => t.Id == chat.ThreadId);
            thread.NextMessageSeq = 1;
            db.Messages.Add(new Message
            {
                ThreadId = chat.ThreadId,
                Seq = 0,
                Role = "user",
                Blocks = [new JObject { ["type"] = "text", ["text"] = "Start" }],
                AuthorAccountId = setup.AccountId,
                CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
            });
            await db.SaveChangesAsync();
        }

        await SeedRunAsync(chat.ThreadId, setup.Bots["Planner"], "completed", createdAt: DateTimeOffset.UtcNow);
        await SeedRunAsync(chat.ThreadId, setup.Bots["Coder"], "completed", createdAt: DateTimeOffset.UtcNow);

        var ids = await HandoffAsync(chat.ThreadId, setup.Bots["Research"], "@Planner go", new RunOptions { MaxGroupReplies = 2 });

        Assert.Empty(ids);
        Assert.Equal(2, (await RunsAsync(chat.ThreadId)).Count);
        await using var check = Scope();
        var messages = await Db(check).Messages.Where(m => m.ThreadId == chat.ThreadId).OrderBy(m => m.Seq).ToListAsync();
        var system = Assert.Single(messages, m => m.Role == "system");
        Assert.Single(system.Blocks.OfType<JObject>());
        Assert.Contains("after 2 replies", system.Blocks.OfType<JObject>().Single()["text"]!.Value<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stop_cancels_the_runs_of_two_bots()
    {
        var setup = await SetupAsync("Research", "Research", "Planner", "Coder");
        var chat = await NewGroupChatAsync(setup);
        await SeedRunAsync(chat.ThreadId, setup.Bots["Coder"], "queued", [setup.Bots["Planner"]]);
        await SeedRunAsync(chat.ThreadId, setup.Bots["Planner"], "running", [setup.Bots["Coder"]]);

        var stop = await setup.Client.PostAsync($"/api/spaces/{setup.SpaceId}/threads/{chat.ThreadId}/run/stop", null);
        Assert.Equal(HttpStatusCode.NoContent, stop.StatusCode);

        var runs = await RunsAsync(chat.ThreadId);
        Assert.Equal(2, runs.Count);
        Assert.All(runs, r => Assert.Equal("cancelled", r.Status));
        Assert.All(runs, r => Assert.Empty(r.AskedBy));
    }

    [Fact]
    public async Task The_state_of_a_group_chat_lists_its_bots()
    {
        var setup = await SetupAsync("Research", "Research", "Planner", "Coder");
        var chat = await NewGroupChatAsync(setup);
        await SeedRunAsync(chat.ThreadId, setup.Bots["Research"], "completed", createdAt: DateTimeOffset.UtcNow.AddMinutes(-3));
        await SeedRunAsync(chat.ThreadId, setup.Bots["Planner"], "failed", createdAt: DateTimeOffset.UtcNow.AddMinutes(-2));
        await using (var scope = Scope())
        {
            var db = Db(scope);
            var failed = await db.Runs.SingleAsync(r => r.BotId == setup.Bots["Planner"]);
            failed.Error = "boom";
            await db.SaveChangesAsync();
        }

        await SeedRunAsync(chat.ThreadId, setup.Bots["Coder"], "running", createdAt: DateTimeOffset.UtcNow.AddMinutes(-1));

        var state = await setup.Client.GetTokenAsync($"/api/spaces/{setup.SpaceId}/threads/{chat.ThreadId}/run");
        Assert.Equal("running", state.Prop("status").Str());
        var bots = state.Prop("bots").Items().ToList();
        Assert.Equal(2, bots.Count);
        Assert.Contains(bots, b => b.Prop("botId").Str() == setup.Bots["Coder"].ToString() && b.Prop("status").Str() == "running");
        Assert.Contains(bots, b => b.Prop("botId").Str() == setup.Bots["Planner"].ToString() && b.Prop("status").Str() == "failed" && b.Prop("error").Str() == "boom");
    }

    [Fact]
    public async Task A_group_thread_refuses_both_ids_and_a_group_of_another_space()
    {
        var setup = await SetupAsync("Alpha", "Alpha", "Beta");
        var path = $"/api/spaces/{setup.SpaceId}/threads";
        Assert.Equal(HttpStatusCode.BadRequest, (await setup.Client.PostJsonAsync(path, new { botId = setup.Bots["Alpha"], groupId = setup.GroupId })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await setup.Client.PostJsonAsync(path, new { groupId = Guid.NewGuid() })).StatusCode);
    }

    [Fact]
    public async Task A_group_chat_with_no_members_refuses_a_send_before_saving()
    {
        var setup = await SetupAsync("Alpha", "Alpha", "Beta");
        var chat = await NewGroupChatAsync(setup);
        await using (var scope = Scope())
        {
            var db = Db(scope);
            db.BotGroupMembers.RemoveRange(db.BotGroupMembers.Where(m => m.GroupId == setup.GroupId));
            await db.SaveChangesAsync();
        }

        var response = await setup.Client.PostJsonAsync($"/api/spaces/{setup.SpaceId}/threads/{chat.ThreadId}/messages", new { text = "Hello" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("This group has no bots. Add a bot to the group first.", (await response.Content.ReadTokenAsync()).Prop("error").Str());

        await using var check = Scope();
        Assert.Empty(await Db(check).Messages.Where(m => m.ThreadId == chat.ThreadId).ToListAsync());
    }
}
