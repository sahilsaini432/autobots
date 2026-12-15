using System.Net;
using Autobots.Agent;
using Autobots.Auth;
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

    public string Id => MessagingCatalog.Discord;

    public int Opened { get; private set; }

    public bool Closed { get; private set; }

    public List<(string ConversationId, string Text)> Sent { get; } = [];

    public Task<string> VerifyAsync(string credential, CancellationToken cancellationToken) =>
        credential == BadCredential ? throw new InvalidRequestException("The app did not accept this token.") : Task.FromResult("TestBot");

    public Task<IMessagingSession> OpenAsync(string credential, Func<InboundMessage, Task> onMessage, CancellationToken cancellationToken)
    {
        Opened++;
        Closed = false;
        _onMessage = onMessage;
        return Task.FromResult<IMessagingSession>(new Session(this));
    }

    public Task ReceiveAsync(InboundMessage message) => _onMessage!(message);

    private sealed class Session(FakeMessagingProvider owner) : IMessagingSession
    {
        public Task SendAsync(string conversationId, string text, CancellationToken cancellationToken)
        {
            owner.Sent.Add((conversationId, text));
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
        s.Client.PutJsonAsync(Path(s, "/discord"), new { credential = token });

    [Fact]
    public async Task The_catalog_names_the_apps_and_the_credential()
    {
        var s = await NewSetupAsync();

        var apps = await s.Client.GetTokenAsync("/api/messaging-apps");

        var discord = Assert.Single(apps.Items());
        Assert.Equal("discord", discord.Prop("id").Str());
        Assert.Equal("Bot token", discord.Prop("credentialLabel").Str());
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
    public async Task A_refused_credential_or_an_unknown_app_is_a_bad_request()
    {
        var s = await NewSetupAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await ConnectAsync(s, FakeMessagingProvider.BadCredential)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Client.PutJsonAsync(Path(s, "/unknown"), new { credential = Token })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Client.PutJsonAsync(Path(s, "/discord"), new { credential = " " })).StatusCode);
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

    [Theory]
    [InlineData("short", 10, new[] { "short" })]
    [InlineData("aaaa bbbb cccc", 9, new[] { "aaaa bbbb", "cccc" })]
    [InlineData("abcdefghij", 4, new[] { "abcd", "efgh", "ij" })]
    [InlineData("one\ntwo three", 8, new[] { "one\ntwo", "three" })]
    public void Long_text_is_split_at_natural_breaks(string text, int limit, string[] expected) =>
        Assert.Equal(expected, TextChunks.Split(text, limit));
}
