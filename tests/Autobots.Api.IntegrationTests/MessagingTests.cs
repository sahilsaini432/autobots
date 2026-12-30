using System.Net;
using Autobots.Agent;
using Autobots.Agent.Tools;
using Autobots.Auth;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Autobots.Messaging;
using Autobots.Models;
using Autobots.Serialization;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;

namespace Autobots.Api.IntegrationTests;

/// <summary>A messaging app that needs no network. A test sends a message into it and reads what the bot sent back.</summary>
internal sealed class FakeMessagingProvider : IMessagingProvider
{
    public const string BadCredential = "bad-token";

    private Func<InboundMessage, Task>? _onMessage;
    private readonly object _openLock = new();

    public string Id { get; set; } = MessagingCatalog.Discord;

    public int Opened { get; private set; }

    public TaskCompletionSource? FirstOpenStarted { get; set; }

    public TaskCompletionSource? SecondOpenStarted { get; set; }

    public TaskCompletionSource? OpenGate { get; set; }

    public bool Closed { get; private set; }

    public bool FailOpen { get; set; }

    public bool IsLost { get; set; }

    public string? RefusedConversationId { get; set; }

    public List<string> OpenedCredentials { get; } = [];

    public List<(string ConversationId, string Text)> Sent { get; } = [];

    public List<string?> SentReplyAddresses { get; } = [];

    public Task<string> VerifyAsync(string credential, CancellationToken cancellationToken) =>
        credential == BadCredential ? throw new InvalidRequestException("The app did not accept this token.") : Task.FromResult("TestBot");

    public async Task<IMessagingSession> OpenAsync(string credential, Func<InboundMessage, Task> onMessage, CancellationToken cancellationToken)
    {
        int call;
        lock (_openLock)
        {
            Opened++;
            call = Opened;
            OpenedCredentials.Add(credential);
        }

        if (FailOpen)
        {
            throw new InvalidOperationException("The fake provider could not open.");
        }

        if (call == 1)
        {
            FirstOpenStarted?.TrySetResult();
            if (OpenGate is not null)
            {
                await OpenGate.Task.WaitAsync(cancellationToken);
            }
        }
        else
        {
            SecondOpenStarted?.TrySetResult();
        }

        Closed = false;
        _onMessage = onMessage;
        return new Session(this);
    }

    public Task ReceiveAsync(InboundMessage message) => _onMessage!(message);

    private sealed class Session(FakeMessagingProvider owner) : IMessagingSession
    {
        public bool IsLost => owner.IsLost;

        public Task SendAsync(string conversationId, string? replyAddress, string text, CancellationToken cancellationToken)
        {
            if (owner.RefusedConversationId == conversationId)
            {
                throw new InvalidOperationException("The fake provider refused this conversation.");
            }

            owner.Sent.Add((conversationId, text));
            owner.SentReplyAddresses.Add(replyAddress);
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            owner.Closed = true;
            return ValueTask.CompletedTask;
        }
    }
}

[Collection(ApiTestGroup.Name)]
public sealed class MessagingTests(ApiFixture api)
{
    private const string Token = "fake-token-for-tests";

    private sealed record Setup(HttpClient Client, string SpaceId, string BotId, FakeMessagingProvider Provider, MessagingHost Host, IServiceProvider Services);

    private async Task<Setup> NewSetupAsync()
    {
        var provider = new FakeMessagingProvider();
        var factory = api.Instance.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IMessagingProvider>();
            services.AddSingleton<IMessagingProvider>(provider);
        }));
        var (_, email, _) = await TestAccounts.SignUpAsync(api);
        var client = factory.CreateClient();
        var signIn = await client.PostJsonAsync("/api/auth/sign-in", new { email, password = TestAccounts.Password });
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Bearer", (await signIn.Content.ReadTokenAsync()).Prop("accessToken").Str());
        var spaceId = (await client.GetTokenAsync("/api/spaces")).Items().First().Prop("id").Str()!;
        var bot = await client.PostJsonAsync($"/api/spaces/{spaceId}/bots", new { name = "Helper", instructions = "Be brief.", color = "blue" });
        var botId = (await bot.Content.ReadTokenAsync()).Prop("id").Str()!;
        var services = factory.Services;
        // Connections from earlier tests share the database. Remove them so this host opens only its own.
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
            await db.MessagingConversations.ExecuteDeleteAsync();
            await db.MessagingConnections.Where(c => c.BotId != Guid.Parse(botId)).ExecuteDeleteAsync();
        }

        var host = new MessagingHost(
            services.GetRequiredService<IServiceScopeFactory>(),
            services.GetRequiredService<MessagingProviders>(),
            new MessagingRelay(services.GetRequiredService<IServiceScopeFactory>(), services.GetRequiredService<RunOptions>(), services.GetRequiredService<IRunWaker>()),
            services.GetRequiredService<SecretProtector>(),
            new MessagingOptions(),
            NullLogger<MessagingHost>.Instance);
        return new Setup(client, spaceId, botId, provider, host, services);
    }

    private static string Path(Setup s, string suffix = "") => $"/api/spaces/{s.SpaceId}/bots/{s.BotId}/messaging{suffix}";

    private static Task<HttpResponseMessage> ConnectAsync(Setup s, string token = Token) =>
        s.Client.PutJsonAsync(Path(s, "/discord"), new { fields = new Dictionary<string, string?> { ["token"] = token } });

    private static Task<HttpResponseMessage> ConnectTeamsAsync(Setup s, Dictionary<string, string?>? fields = null) =>
        s.Client.PutJsonAsync(Path(s, "/teams"), new { fields });

    private static RunOptions SlowHeartbeat()
    {
        var options = ApiFixture.FastRuns();
        options.HeartbeatInterval = TimeSpan.FromHours(1);
        return options;
    }

    private static RunExecutor NewExecutor(Setup s, FakeModel model) =>
        new(s.Services.GetRequiredService<IServiceScopeFactory>(), model, SlowHeartbeat(), NullLogger<RunExecutor>.Instance);

    /// <summary>Adds a thread, its conversation and a run, as an inbound message does, without starting the run.</summary>
    private static async Task<(Guid RunId, Guid ThreadId)> SeedRunAsync(Setup s, string externalId = "dm-1")
    {
        Guid threadId;
        await using (var scope = s.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
            var connection = await db.MessagingConnections.SingleAsync(c => c.BotId == Guid.Parse(s.BotId));
            var thread = new ChatThread { SpaceId = connection.SpaceId, BotId = connection.BotId, AccountId = connection.AccountId };
            db.Threads.Add(thread);
            db.MessagingConversations.Add(new MessagingConversation { ConnectionId = connection.Id, ExternalId = externalId, ThreadId = thread.Id });
            await db.SaveChangesAsync();
            threadId = thread.Id;
        }

        return (await SeedRunOnThreadAsync(s, threadId), threadId);
    }

    /// <summary>Adds a user message and a run to a thread, without starting the run.</summary>
    private static async Task<Guid> SeedRunOnThreadAsync(Setup s, Guid threadId)
    {
        await using var scope = s.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var thread = await db.Threads.SingleAsync(t => t.Id == threadId);
        Guid? runId = null;
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            db.Messages.Add(new Message { ThreadId = thread.Id, Seq = thread.NextMessageSeq++, Role = "user", Blocks = [new JObject { ["type"] = "text", ["text"] = "Hi" }] });
            await db.SaveChangesAsync();
            runId = await RunDispatch.AttachAsync(db, thread, SlowHeartbeat(), CancellationToken.None);
            await transaction.CommitAsync();
        });
        return runId ?? throw new InvalidOperationException("No run was made.");
    }

    private static async Task FailRunAsync(Setup s, Guid runId)
    {
        var model = new FakeModel().Use(_ => throw new InvalidOperationException("secret-boom"));
        var executor = NewExecutor(s, model);
        Assert.Equal(RunOutcome.Retry, await executor.ExecuteAsync(runId));
        Assert.Equal(RunOutcome.Retry, await executor.ExecuteAsync(runId));
        Assert.Equal(RunOutcome.Failed, await executor.ExecuteAsync(runId));
    }

    [Fact]
    public async Task The_catalog_names_the_apps_and_the_credential()
    {
        var s = await NewSetupAsync();

        var apps = await s.Client.GetTokenAsync("/api/messaging-apps");

        var items = apps.Items().ToList();
        Assert.Equal(3, items.Count);
        var discord = items[0];
        Assert.Equal("discord", discord.Prop("id").Str());
        Assert.Equal("Discord", discord.Prop("label").Str());
        Assert.Equal("Create an application in the Discord developer portal, add a bot and copy its token.", discord.Prop("help").Str());
        var discordField = Assert.Single(discord.Prop("fields").Items());
        Assert.Equal("token", discordField.Prop("name").Str());
        Assert.Equal("Bot token", discordField.Prop("label").Str());
        Assert.True(discordField.Prop("secret").Bool());

        var teams = items[1];
        Assert.Equal("teams", teams.Prop("id").Str());
        Assert.Equal("Microsoft Teams", teams.Prop("label").Str());
        Assert.Equal("Install the Teams CLI and run teams app create --name \"My bot\" --messaging-mode socket. Copy the three values that it shows. Each bot needs its own Teams app.", teams.Prop("help").Str());
        var teamsFields = teams.Prop("fields").Items().Select(f => (f.Prop("name").Str(), f.Prop("label").Str(), f.Prop("secret").Bool())).ToList();
        Assert.Equal([("clientId", "Client ID", false), ("clientSecret", "Client secret", true), ("tenantId", "Tenant ID", false)], teamsFields);
    }

    [Fact]
    public async Task Notifications_require_an_explicit_direct_chat_and_cannot_be_redirected_by_a_new_DM()
    {
        var s = await NewSetupAsync();
        await ConnectAsync(s);
        await s.Host.PassAsync(CancellationToken.None);
        await s.Provider.ReceiveAsync(new InboundMessage("choose-me", "owner-dm", "Test owner", "Hello", true, []));
        await s.Services.GetRequiredService<RunHost>().WhenIdleAsync();

        await using var scope = s.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var connection = await db.MessagingConnections.SingleAsync(c => c.BotId == Guid.Parse(s.BotId));
        var destination = await db.MessagingConversations.SingleAsync(c => c.ConnectionId == connection.Id);
        var tools = s.Services.GetServices<IBotToolSource>().OfType<NotifyToolSource>().Single();
        Assert.Empty(await tools.ToolsAsync(connection.BotId, true, CancellationToken.None));

        var saved = await s.Client.PutJsonAsync(Path(s, "/discord/notifications"), new { threadId = destination.ThreadId });
        Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);
        await s.Provider.ReceiveAsync(new InboundMessage("not-owner", "stranger-dm", "Other person", "Hello", true, []));
        await s.Services.GetRequiredService<RunHost>().WhenIdleAsync();

        var run = await db.Runs.FirstAsync(r => r.ThreadId == destination.ThreadId);
        var tool = Assert.Single(await tools.ToolsAsync(connection.BotId, true, CancellationToken.None));
        var context = new ToolContext(scope.ServiceProvider, connection.SpaceId, connection.BotId, run.ThreadId, connection.AccountId, run.Id, "notify-test");
        var args = new JObject { ["message"] = "Review the pull request at https://github.com/example/project/pull/42." };
        await tool.RunAsync(args, context, CancellationToken.None);
        await tool.RunAsync(args, context, CancellationToken.None);
        await s.Host.PassAsync(CancellationToken.None);

        var notice = Assert.Single(s.Provider.Sent, m => m.Text.Contains("Review the pull request", StringComparison.Ordinal));
        Assert.Equal("owner-dm", notice.ConversationId);
        await Assert.ThrowsAsync<ToolInputException>(() => tool.RunAsync(args, context with { AccountId = Guid.NewGuid(), CallId = "other" }, CancellationToken.None));
        Assert.Equal(HttpStatusCode.BadRequest,
            (await s.Client.PutJsonAsync(Path(s, "/discord/notifications"), new { threadId = Guid.NewGuid() })).StatusCode);
    }

    [Fact]
    public async Task A_credential_is_stored_encrypted_and_never_sent_back()
    {
        var s = await NewSetupAsync();

        var response = await ConnectAsync(s);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(Token, body, StringComparison.Ordinal);
        var list = await s.Client.GetTokenAsync(Path(s));
        Assert.Equal("TestBot", Assert.Single(list.Items()).Prop("externalName").Str());
        await using var scope = s.Services.CreateAsyncScope();
        var stored = await scope.ServiceProvider.GetRequiredService<AutobotsDbContext>().MessagingConnections.SingleAsync(c => c.BotId == Guid.Parse(s.BotId));
        Assert.DoesNotContain(Token, stored.EncryptedCredential, StringComparison.Ordinal);
        Assert.Equal(Token, scope.ServiceProvider.GetRequiredService<SecretProtector>().Unprotect(stored.EncryptedCredential));
    }

    [Fact]
    public async Task A_teams_connection_without_the_tenant_id_is_a_bad_request()
    {
        var s = await NewSetupAsync();
        s.Provider.Id = MessagingCatalog.Teams;

        var response = await ConnectTeamsAsync(s, new Dictionary<string, string?> { ["clientId"] = "client-1", ["clientSecret"] = "secret-1" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Enter the tenant ID.", (await response.Content.ReadTokenAsync()).Prop("error").Str());
        Assert.Empty((await s.Client.GetTokenAsync(Path(s))).Items());
    }

    [Fact]
    public async Task A_teams_credential_is_stored_as_json_and_never_sent_back()
    {
        var s = await NewSetupAsync();
        s.Provider.Id = MessagingCatalog.Teams;

        var response = await ConnectTeamsAsync(s, new Dictionary<string, string?> { ["clientId"] = "client-1", ["clientSecret"] = "secret-1", ["tenantId"] = "tenant-1", ["extra"] = "ignored" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("secret-1", body, StringComparison.Ordinal);
        await using var scope = s.Services.CreateAsyncScope();
        var stored = await scope.ServiceProvider.GetRequiredService<AutobotsDbContext>().MessagingConnections.SingleAsync(c => c.BotId == Guid.Parse(s.BotId));
        var credential = Json.Parse(scope.ServiceProvider.GetRequiredService<SecretProtector>().Unprotect(stored.EncryptedCredential));
        Assert.Equal("client-1", credential.Prop("clientId").Str());
        Assert.Equal("secret-1", credential.Prop("clientSecret").Str());
        Assert.Equal("tenant-1", credential.Prop("tenantId").Str());
        Assert.False(credential.Has("extra"));
    }

    [Fact]
    public async Task A_refused_credential_or_an_unknown_app_is_a_bad_request()
    {
        var s = await NewSetupAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await ConnectAsync(s, FakeMessagingProvider.BadCredential)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Client.PutJsonAsync(Path(s, "/unknown"), new { fields = new Dictionary<string, string?> { ["token"] = Token } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ConnectAsync(s, " ")).StatusCode);
        Assert.Empty((await s.Client.GetTokenAsync(Path(s))).Items());
    }

    [Fact]
    public async Task A_direct_message_gets_a_reply_in_the_same_conversation_and_a_repeat_adds_nothing()
    {
        var s = await NewSetupAsync();
        api.Model.Use(_ => FakeModel.Tokens("Hello", " there."));
        await ConnectAsync(s);
        await s.Host.PassAsync(CancellationToken.None);
        Assert.Equal(1, s.Provider.Opened);

        var inbound = new InboundMessage("m1", "dm-1", "Ann", "Hi bot", IsDirect: true, []);
        await s.Provider.ReceiveAsync(inbound);
        await s.Provider.ReceiveAsync(inbound);
        await s.Services.GetRequiredService<RunHost>().WhenIdleAsync();
        await s.Host.PassAsync(CancellationToken.None);
        await s.Host.PassAsync(CancellationToken.None);

        Assert.Equal([("dm-1", "Hello there.")], s.Provider.Sent);
        Assert.Equal("Hi bot", api.Model.Calls.Single().Messages[1].Text);

        await s.Provider.ReceiveAsync(new InboundMessage("m2", "dm-1", "Ann", "Again", IsDirect: true, []));
        await s.Services.GetRequiredService<RunHost>().WhenIdleAsync();
        await s.Host.PassAsync(CancellationToken.None);

        Assert.Equal(2, s.Provider.Sent.Count);
        await using var scope = s.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var botId = Guid.Parse(s.BotId);
        var conversation = await (from c in db.MessagingConversations
                                  join k in db.MessagingConnections on c.ConnectionId equals k.Id
                                  where k.BotId == botId
                                  select c).SingleAsync();
        var thread = await db.Threads.SingleAsync(t => t.Id == conversation.ThreadId);
        Assert.Equal(4, thread.NextMessageSeq);
        Assert.Equal(3, conversation.DeliveredSeq);
    }

    [Fact]
    public async Task The_reply_address_of_the_newest_message_reaches_send()
    {
        var s = await NewSetupAsync();
        api.Model.Use(_ => FakeModel.Tokens("Hello."));
        await ConnectAsync(s);
        await s.Host.PassAsync(CancellationToken.None);

        await s.Provider.ReceiveAsync(new InboundMessage("m1", "dm-1", "Ann", "Hi bot", IsDirect: true, [], ReplyAddress: "https://service.example.test/first"));
        await s.Services.GetRequiredService<RunHost>().WhenIdleAsync();
        await s.Host.PassAsync(CancellationToken.None);
        Assert.Equal(["https://service.example.test/first"], s.Provider.SentReplyAddresses);

        api.Model.Use(_ => FakeModel.Tokens("Again."));
        await s.Provider.ReceiveAsync(new InboundMessage("m2", "dm-1", "Ann", "Again", IsDirect: true, [], ReplyAddress: "https://service.example.test/second"));
        await s.Services.GetRequiredService<RunHost>().WhenIdleAsync();
        await s.Host.PassAsync(CancellationToken.None);
        Assert.Equal(["https://service.example.test/first", "https://service.example.test/second"], s.Provider.SentReplyAddresses);
    }

    [Fact]
    public async Task A_group_message_names_its_sender_and_a_file_is_named_in_the_text()
    {
        var s = await NewSetupAsync();
        api.Model.Use(_ => FakeModel.Tokens("Seen."));
        await ConnectAsync(s);
        await s.Host.PassAsync(CancellationToken.None);

        await s.Provider.ReceiveAsync(new InboundMessage(
            "m1", "thread-9", "Ann", "Read this", IsDirect: false, [new InboundFile("a.txt", "text/plain", 12, "https://files.example.test/a.txt")]));
        await s.Services.GetRequiredService<RunHost>().WhenIdleAsync();
        await s.Host.PassAsync(CancellationToken.None);

        Assert.Equal("Ann: Read this\n[File: a.txt (text/plain, 12 bytes) https://files.example.test/a.txt]", api.Model.Calls.Single().Messages[1].Text);
        Assert.Equal([("thread-9", "Seen.")], s.Provider.Sent);
    }

    [Fact]
    public async Task A_reply_that_is_still_streaming_is_not_sent_yet()
    {
        var s = await NewSetupAsync();
        var started = new TaskCompletionSource();
        var gate = new TaskCompletionSource();
        api.Model.Use(_ => StreamAsync());
        async IAsyncEnumerable<string> StreamAsync()
        {
            yield return "Part";
            started.TrySetResult();
            await gate.Task;
            yield return " two.";
        }

        await ConnectAsync(s);
        await s.Host.PassAsync(CancellationToken.None);
        await s.Provider.ReceiveAsync(new InboundMessage("m1", "dm-1", "Ann", "Go", IsDirect: true, []));
        await started.Task;

        await s.Host.PassAsync(CancellationToken.None);
        Assert.Empty(s.Provider.Sent);

        gate.SetResult();
        await s.Services.GetRequiredService<RunHost>().WhenIdleAsync();
        await s.Host.PassAsync(CancellationToken.None);
        Assert.Equal([("dm-1", "Part two.")], s.Provider.Sent);
    }

    [Fact]
    public async Task A_refused_conversation_does_not_block_the_others()
    {
        var s = await NewSetupAsync();
        await ConnectAsync(s);
        await s.Host.PassAsync(CancellationToken.None);
        var runIds = new[]
        {
            (await SeedRunAsync(s, "dm-0")).RunId,
            (await SeedRunAsync(s, "dm-1")).RunId,
            (await SeedRunAsync(s, "dm-2")).RunId,
        };
        var executor = NewExecutor(s, new FakeModel().Use(_ => FakeModel.Tokens("Hello.")));
        foreach (var runId in runIds)
        {
            Assert.Equal(RunOutcome.Completed, await executor.ExecuteAsync(runId));
        }

        s.Provider.RefusedConversationId = "dm-1";
        await s.Host.PassAsync(CancellationToken.None);

        Assert.Contains(("dm-0", "Hello."), s.Provider.Sent);
        Assert.Contains(("dm-2", "Hello."), s.Provider.Sent);
        Assert.DoesNotContain(s.Provider.Sent, sent => sent.ConversationId == "dm-1");
        await using (var scope = s.Services.CreateAsyncScope())
        {
            var conversation = await scope.ServiceProvider.GetRequiredService<AutobotsDbContext>().MessagingConversations.SingleAsync(c => c.ExternalId == "dm-1");
            Assert.Equal(0, conversation.DeliveredSeq);
        }

        s.Provider.RefusedConversationId = null;
        await s.Host.PassAsync(CancellationToken.None);

        Assert.Equal(1, s.Provider.Sent.Count(sent => sent.ConversationId == "dm-0"));
        Assert.Equal(1, s.Provider.Sent.Count(sent => sent.ConversationId == "dm-1"));
        Assert.Equal(1, s.Provider.Sent.Count(sent => sent.ConversationId == "dm-2"));
        Assert.Equal(3, s.Provider.Sent.Count);
    }

    [Fact]
    public async Task A_lost_session_closes_and_opens_again()
    {
        var s = await NewSetupAsync();
        await ConnectAsync(s);
        await s.Host.PassAsync(CancellationToken.None);
        Assert.Equal(1, s.Provider.Opened);
        Assert.False(s.Provider.Closed);

        s.Provider.IsLost = true;
        s.Host.WakeSync();
        await s.Host.PassAsync(CancellationToken.None);

        Assert.Equal(2, s.Provider.Opened);
        // The new session was opened after the old one closed, so Closed is cleared by the new OpenAsync.
        Assert.False(s.Provider.Closed);
    }

    [Fact]
    public async Task Connections_open_at_the_same_time()
    {
        var s = await NewSetupAsync();
        var secondBot = await s.Client.PostJsonAsync($"/api/spaces/{s.SpaceId}/bots", new { name = "Second", instructions = "Be brief.", color = "blue" });
        var secondBotId = (await secondBot.Content.ReadTokenAsync()).Prop("id").Str()!;
        await ConnectAsync(s, "first-token");
        await s.Client.PutJsonAsync($"/api/spaces/{s.SpaceId}/bots/{secondBotId}/messaging/discord", new { fields = new Dictionary<string, string?> { ["token"] = "second-token" } });
        s.Provider.FirstOpenStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        s.Provider.SecondOpenStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        s.Provider.OpenGate = gate;

        var pass = s.Host.PassAsync(CancellationToken.None);
        await s.Provider.FirstOpenStarted.Task;
        await s.Provider.SecondOpenStarted.Task;
        gate.TrySetResult();
        await pass;

        Assert.Equal(2, s.Provider.Opened);
        Assert.Equal(["first-token", "second-token"], s.Provider.OpenedCredentials.OrderBy(c => c, StringComparer.Ordinal).ToList());

        s.Host.WakeSync();
        await s.Host.PassAsync(CancellationToken.None);
        Assert.Equal(2, s.Provider.Opened);
    }

    [Fact]
    public async Task A_replaced_credential_opens_a_new_session_with_the_new_value()
    {
        var s = await NewSetupAsync();
        await ConnectAsync(s, "first-token");
        await s.Host.PassAsync(CancellationToken.None);
        Assert.Equal(1, s.Provider.Opened);

        await ConnectAsync(s, "second-token");
        s.Host.WakeSync();
        await s.Host.PassAsync(CancellationToken.None);

        Assert.Equal(2, s.Provider.Opened);
        Assert.Equal(["first-token", "second-token"], s.Provider.OpenedCredentials);
    }

    [Fact]
    public async Task A_failed_open_waits_before_the_next_try_and_a_new_credential_tries_at_once()
    {
        var s = await NewSetupAsync();
        var host = new MessagingHost(
            s.Services.GetRequiredService<IServiceScopeFactory>(),
            new MessagingProviders([s.Provider]),
            new MessagingRelay(s.Services.GetRequiredService<IServiceScopeFactory>(), s.Services.GetRequiredService<RunOptions>(), s.Services.GetRequiredService<IRunWaker>()),
            s.Services.GetRequiredService<SecretProtector>(),
            new MessagingOptions { SyncInterval = TimeSpan.FromMinutes(10) },
            NullLogger<MessagingHost>.Instance);
        await ConnectAsync(s);
        s.Provider.FailOpen = true;

        host.WakeSync();
        await host.PassAsync(CancellationToken.None);
        Assert.Equal(1, s.Provider.Opened);

        host.WakeSync();
        await host.PassAsync(CancellationToken.None);
        Assert.Equal(1, s.Provider.Opened);

        await ConnectAsync(s, "new-token");
        host.WakeSync();
        await host.PassAsync(CancellationToken.None);
        Assert.Equal(2, s.Provider.Opened);
        Assert.Equal(["fake-token-for-tests", "new-token"], s.Provider.OpenedCredentials);
    }

    [Fact]
    public async Task Disconnecting_closes_the_connection_and_frees_the_lease()
    {
        var s = await NewSetupAsync();
        await ConnectAsync(s);
        await s.Host.PassAsync(CancellationToken.None);
        Assert.False(s.Provider.Closed);

        var removed = await s.Client.DeleteAsync(Path(s, "/discord"));
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        s.Host.WakeSync();
        await s.Host.PassAsync(CancellationToken.None);

        Assert.True(s.Provider.Closed);
        Assert.Equal(HttpStatusCode.NotFound, (await s.Client.DeleteAsync(Path(s, "/discord"))).StatusCode);
    }

    [Fact]
    public async Task Only_one_host_holds_a_connection()
    {
        var s = await NewSetupAsync();
        var other = new FakeMessagingProvider();
        await ConnectAsync(s);
        await s.Host.PassAsync(CancellationToken.None);

        var second = new MessagingHost(
            s.Services.GetRequiredService<IServiceScopeFactory>(),
            new MessagingProviders([other]),
            new MessagingRelay(s.Services.GetRequiredService<IServiceScopeFactory>(), s.Services.GetRequiredService<RunOptions>(), s.Services.GetRequiredService<IRunWaker>()),
            s.Services.GetRequiredService<SecretProtector>(),
            new MessagingOptions(),
            NullLogger<MessagingHost>.Instance);
        second.WakeSync();
        await second.PassAsync(CancellationToken.None);

        Assert.Equal(0, other.Opened);
        await s.Host.CloseAllAsync();
        second.WakeSync();
        await second.PassAsync(CancellationToken.None);
        Assert.Equal(1, other.Opened);
        await second.CloseAllAsync();
    }

    [Fact]
    public async Task A_run_waiting_for_approval_sends_the_approval_line_one_time()
    {
        var s = await NewSetupAsync();
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = _ => FakeModel.ToolCall("install_skill", new() { ["chat_file"] = "skill.zip" });
        await ConnectAsync(s);
        await s.Host.PassAsync(CancellationToken.None);

        await s.Provider.ReceiveAsync(new InboundMessage("m1", "dm-1", "Ann", "Install it", IsDirect: true, []));
        await s.Services.GetRequiredService<RunHost>().WhenIdleAsync();
        await s.Host.PassAsync(CancellationToken.None);

        Assert.Equal([("dm-1", "I need your approval to use `install_skill`. Open Autobots to decide.")], s.Provider.Sent);

        await s.Host.PassAsync(CancellationToken.None);
        Assert.Single(s.Provider.Sent);
    }

    [Fact]
    public async Task A_run_that_fails_for_good_sends_the_failure_line_one_time()
    {
        var s = await NewSetupAsync();
        await ConnectAsync(s);
        await s.Host.PassAsync(CancellationToken.None);
        var (runId, _) = await SeedRunAsync(s);
        await FailRunAsync(s, runId);
        await using (var scope = s.Services.CreateAsyncScope())
        {
            var run = await scope.ServiceProvider.GetRequiredService<AutobotsDbContext>().Runs.SingleAsync(r => r.Id == runId);
            Assert.Equal("failed", run.Status);
            Assert.Equal("secret-boom", run.Error);
        }

        await s.Host.PassAsync(CancellationToken.None);

        Assert.Equal([("dm-1", "I could not finish the reply. Open Autobots to see the error.")], s.Provider.Sent);
        Assert.All(s.Provider.Sent, sent => Assert.DoesNotContain("secret-boom", sent.Text, StringComparison.Ordinal));

        await s.Host.PassAsync(CancellationToken.None);
        Assert.Single(s.Provider.Sent);
    }

    [Fact]
    public async Task A_failure_older_than_noticed_at_sends_nothing()
    {
        var s = await NewSetupAsync();
        await ConnectAsync(s);
        await s.Host.PassAsync(CancellationToken.None);
        var (runId, threadId) = await SeedRunAsync(s);
        await FailRunAsync(s, runId);
        await using (var scope = s.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
            var run = await db.Runs.SingleAsync(r => r.Id == runId);
            var conversation = await db.MessagingConversations.SingleAsync(c => c.ThreadId == threadId);
            conversation.NoticedAt = run.UpdatedAt.AddMinutes(1);
            await db.SaveChangesAsync();
        }

        await s.Host.PassAsync(CancellationToken.None);

        Assert.Empty(s.Provider.Sent);
    }

    [Fact]
    public async Task A_failed_run_with_a_newer_completed_run_sends_nothing()
    {
        var s = await NewSetupAsync();
        await ConnectAsync(s);
        await s.Host.PassAsync(CancellationToken.None);
        var (firstRunId, threadId) = await SeedRunAsync(s);
        await FailRunAsync(s, firstRunId);
        var secondRunId = await SeedRunOnThreadAsync(s, threadId);
        await using (var scope = s.Services.CreateAsyncScope())
        {
            var run = await scope.ServiceProvider.GetRequiredService<AutobotsDbContext>().Runs.SingleAsync(r => r.Id == secondRunId);
            run.CreatedAt = DateTimeOffset.UtcNow.AddMinutes(1);
            await scope.ServiceProvider.GetRequiredService<AutobotsDbContext>().SaveChangesAsync();
        }

        var model = new FakeModel().Use(_ => FakeModel.Tokens("Fine."));
        Assert.Equal(RunOutcome.Completed, await NewExecutor(s, model).ExecuteAsync(secondRunId));

        await s.Host.PassAsync(CancellationToken.None);

        Assert.Equal([("dm-1", "Fine.")], s.Provider.Sent);
    }

    [Theory]
    [InlineData("short", 10, new[] { "short" })]
    [InlineData("aaaa bbbb cccc", 9, new[] { "aaaa bbbb", "cccc" })]
    [InlineData("abcdefghij", 4, new[] { "abcd", "efgh", "ij" })]
    [InlineData("one\ntwo three", 8, new[] { "one\ntwo", "three" })]
    public void Long_text_is_split_at_natural_breaks(string text, int limit, string[] expected) =>
        Assert.Equal(expected, TextChunks.Split(text, limit));
}
