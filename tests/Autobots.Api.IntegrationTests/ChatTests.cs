using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Autobots.Serialization;
using Newtonsoft.Json.Linq;
using Autobots.Api.Chats;
using Autobots.Data.Persistence;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace Autobots.Api.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public sealed class ChatTests(ApiFixture api)
{
    private static async Task<string> PersonalSpaceAsync(HttpClient client) =>
        (await client.GetTokenAsync("/api/spaces")).Items().First().Prop("id").Str()!;

    private static async Task<string> CreateThreadAsync(HttpClient client, string spaceId, object? body = null)
    {
        var response = await client.PostJsonAsync($"/api/spaces/{spaceId}/threads", body ?? new { });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadTokenAsync()).Prop("id").Str()!;
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string spaceId, string threadId, object body) =>
        await client.PostJsonAsync($"/api/spaces/{spaceId}/threads/{threadId}/messages", body);

    private static async Task<JToken> MessagesAsync(HttpClient client, string spaceId, string threadId, int afterSeq = -1) =>
        await client.GetTokenAsync($"/api/spaces/{spaceId}/threads/{threadId}/messages?afterSeq={afterSeq}");

    /// <summary>Connects a SignalR client over long polling to an in-memory instance and collects the signals.</summary>
    private static async Task<(HubConnection Connection, List<string> Signals)> ConnectAsync(WebApplicationFactory<Program> instance, HttpClient signedIn)
    {
        var token = signedIn.DefaultRequestHeaders.Authorization!.Parameter;
        var handler = instance.Server.CreateHandler();
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(instance.Server.BaseAddress, ChatExtensions.HubPath), options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => handler;
                options.AccessTokenProvider = () => Task.FromResult(token);
            })
            .AddNewtonsoftJsonProtocol(options => options.PayloadSerializerSettings = Json.Settings)
            .Build();
        var signals = new List<string>();
        connection.On<string>("changed", topic =>
        {
            lock (signals)
            {
                signals.Add(topic);
            }
        });
        await connection.StartAsync();
        return (connection, signals);
    }

    private static async Task WaitForAsync(List<string> signals, string topic)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (true)
        {
            lock (signals)
            {
                if (signals.Contains(topic))
                {
                    return;
                }
            }

            await Task.Delay(20, timeout.Token);
        }
    }

    [Fact]
    public async Task Messages_come_back_in_order_and_a_repeated_nonce_adds_nothing()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = await PersonalSpaceAsync(client);
        var threadId = await CreateThreadAsync(client, spaceId);

        var first = await SendAsync(client, spaceId, threadId, new { text = "  Hello **there**  ", clientNonce = "n1" });
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var again = await SendAsync(client, spaceId, threadId, new { text = "Hello **there**", clientNonce = "n1" });
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        await SendAsync(client, spaceId, threadId, new { text = "Second" });

        var messages = (await MessagesAsync(client, spaceId, threadId)).Items().ToList();
        Assert.Equal(2, messages.Count);
        Assert.Equal([0, 1], messages.Select(m => m.Prop("seq").Int()));
        Assert.Equal("Hello **there**", messages[0].Prop("blocks").At(0).Prop("text").Str());
        Assert.Equal("user", messages[0].Prop("role").Str());
        Assert.Single((await MessagesAsync(client, spaceId, threadId, afterSeq: 0)).Items());

        var list = await client.GetTokenAsync($"/api/spaces/{spaceId}/threads");
        Assert.Equal("Second", Assert.Single(list.Items()).Prop("preview").Str());
    }

    [Fact]
    public async Task A_deleted_thread_is_gone_and_invalid_messages_are_a_400()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = await PersonalSpaceAsync(client);
        var threadId = await CreateThreadAsync(client, spaceId);

        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(client, spaceId, threadId, new { text = "  " })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(client, spaceId, threadId, new { text = "x", attachmentIds = new[] { Guid.NewGuid() } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostJsonAsync($"/api/spaces/{spaceId}/threads", new { botId = Guid.NewGuid() })).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/spaces/{spaceId}/threads/{threadId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/spaces/{spaceId}/threads/{threadId}")).StatusCode);
    }

    [Fact]
    public async Task A_thread_can_be_renamed_and_an_empty_name_removes_the_name()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = await PersonalSpaceAsync(client);
        var threadId = await CreateThreadAsync(client, spaceId);
        var path = $"/api/spaces/{spaceId}/threads/{threadId}";

        var renamed = await client.PatchJsonAsync(path, new { title = "  Trip plan " });
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        Assert.Equal("Trip plan", (await renamed.Content.ReadTokenAsync()).Prop("title").Str());
        Assert.Equal("Trip plan", (await client.GetTokenAsync(path)).Prop("title").Str());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PatchJsonAsync(path, new { title = new string('x', 81) })).StatusCode);

        var cleared = await (await client.PatchJsonAsync(path, new { title = " " })).Content.ReadTokenAsync();
        Assert.Equal(JTokenType.Null, cleared.Prop("title").Type);
    }

    [Fact]
    public async Task A_thread_can_use_a_bot_of_the_space()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = await PersonalSpaceAsync(client);
        var bot = await (await client.PostJsonAsync($"/api/spaces/{spaceId}/bots", new { name = "Helper" })).Content.ReadTokenAsync();

        var threadId = await CreateThreadAsync(client, spaceId, new { botId = bot.Prop("id").Str() });

        var thread = await client.GetTokenAsync($"/api/spaces/{spaceId}/threads/{threadId}");
        Assert.Equal(bot.Prop("id").Str(), thread.Prop("botId").Str());
    }

    [Fact]
    public async Task A_non_member_gets_403_and_another_member_gets_404_for_a_private_thread()
    {
        var (owner, _, _) = await TestAccounts.SignUpAsync(api);
        var (stranger, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = await PersonalSpaceAsync(owner);
        var threadId = await CreateThreadAsync(owner, spaceId);
        var path = $"/api/spaces/{spaceId}/threads";

        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.PostJsonAsync(path, new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.GetAsync($"{path}/{threadId}/messages")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(stranger, spaceId, threadId, new { text = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.DeleteAsync($"{path}/{threadId}")).StatusCode);

        var team = (await (await owner.PostJsonAsync("/api/spaces", new { name = "Team" })).Content.ReadTokenAsync()).Prop("id").Str();
        var teamThread = await CreateThreadAsync(owner, team!);
        var invite = await owner.PostJsonAsync($"/api/spaces/{team}/members", new { email = (await stranger.GetTokenAsync("/api/me")).Prop("email").Str(), role = "member" });
        Assert.True(invite.IsSuccessStatusCode, await invite.Content.ReadAsStringAsync());
        var teamPath = $"/api/spaces/{team}/threads";
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"{teamPath}/{teamThread}/messages")).StatusCode);
        Assert.Empty((await stranger.GetTokenAsync(teamPath)).Items());
    }

    [Fact]
    public async Task An_attachment_is_stored_linked_to_a_message_and_readable_by_the_owner_only()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var (stranger, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = await PersonalSpaceAsync(client);
        var threadId = await CreateThreadAsync(client, spaceId);

        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent("hello file"u8.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        form.Add(file, "file", "..\\notes.txt");
        var upload = await client.PostAsync($"/api/spaces/{spaceId}/attachments", form);
        Assert.Equal(HttpStatusCode.Created, upload.StatusCode);
        var attachment = await upload.Content.ReadTokenAsync();
        Assert.Equal("notes.txt", attachment.Prop("fileName").Str());
        var attachmentId = attachment.Prop("id").Str();
        var url = $"/api/spaces/{spaceId}/attachments/{attachmentId}";

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url)).StatusCode);
        var sent = await SendAsync(client, spaceId, threadId, new { attachmentIds = new[] { attachmentId } });
        Assert.Equal(HttpStatusCode.Created, sent.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(client, spaceId, threadId, new { attachmentIds = new[] { attachmentId } })).StatusCode);

        var read = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal("hello file", await read.Content.ReadAsStringAsync());
        Assert.Equal("nosniff", read.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task A_send_signals_a_second_connection_on_the_same_thread()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = await PersonalSpaceAsync(client);
        var threadId = await CreateThreadAsync(client, spaceId);
        await api.Instance.Services.GetRequiredService<SignalListener>().Ready;
        var topic = ChatTopics.Thread(Guid.Parse(threadId));

        var (watcher, signals) = await ConnectAsync(api.Instance, client);
        await using (watcher)
        {
            await watcher.InvokeAsync("Subscribe", topic);
            Assert.Empty(signals);

            await SendAsync(client, spaceId, threadId, new { text = "Hi" });

            await WaitForAsync(signals, topic);
        }
    }

    [Fact]
    public async Task A_client_cannot_subscribe_to_the_thread_of_another_account()
    {
        var (owner, _, _) = await TestAccounts.SignUpAsync(api);
        var (stranger, _, _) = await TestAccounts.SignUpAsync(api);
        var threadId = await CreateThreadAsync(owner, await PersonalSpaceAsync(owner));

        var (connection, _) = await ConnectAsync(api.Instance, stranger);
        await using (connection)
        {
            await Assert.ThrowsAsync<HubException>(() => connection.InvokeAsync("Subscribe", ChatTopics.Thread(Guid.Parse(threadId))));
            await Assert.ThrowsAsync<HubException>(() => connection.InvokeAsync("Subscribe", "thread:not-a-guid"));
        }
    }

    [Fact]
    public async Task A_signal_crosses_to_a_client_on_another_app_instance()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = await PersonalSpaceAsync(client);
        var threadId = await CreateThreadAsync(client, spaceId);
        using var second = api.StartSecondInstance();
        await second.Services.GetRequiredService<SignalListener>().Ready;
        var topic = ChatTopics.Thread(Guid.Parse(threadId));

        // The watcher connects to the second instance. The message goes in through the first one.
        var (watcher, signals) = await ConnectAsync(second, client);
        await using (watcher)
        {
            await watcher.InvokeAsync("Subscribe", topic);

            await SendAsync(client, spaceId, threadId, new { text = "Across" });

            await WaitForAsync(signals, topic);
        }
    }
}
