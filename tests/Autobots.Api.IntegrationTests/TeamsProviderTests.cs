#pragma warning disable CS0618 // Tests build inbound activities, which the package marks obsolete for construction.
using System.Net;
using Autobots.Auth;
using Autobots.Messaging;
using Autobots.Messaging.Teams;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Teams.Apps;
using Microsoft.Teams.Apps.Schema;
using Microsoft.Teams.Apps.Schema.Entities;
using Microsoft.Teams.Core.Schema;

namespace Autobots.Api.IntegrationTests;

public sealed class TeamsProviderTests
{
    private const string ServiceUrl = "https://smba.trafficmanager.net/amer/";

    private static MessageActivity Activity(
        string text,
        ConversationType conversationType,
        string conversationId,
        string fromId = "user-1",
        string? fromName = "Ann",
        string recipientId = "bot-1")
    {
        var activity = new MessageActivity
        {
            Id = "msg-1",
            Text = text,
            ServiceUrl = new Uri(ServiceUrl),
        };
        // TeamsActivity hides the base slots with read-only casts, so set the base slots.
        ((CoreActivity)activity).From = new TeamsChannelAccount { Id = fromId, Name = fromName };
        ((CoreActivity)activity).Recipient = new TeamsChannelAccount { Id = recipientId, Name = "Bot" };
        ((CoreActivity)activity).Conversation = new TeamsConversation { Id = conversationId, ConversationType = conversationType };
        return activity;
    }

    private static MessageActivity Mention(MessageActivity activity, string id, string name, string mentionText)
    {
        (activity.Entities ??= new EntityList()).Add(new MentionEntity(new ChannelAccount { Id = id, Name = name }, mentionText));
        return activity;
    }

    [Fact]
    public void A_personal_message_is_direct_and_needs_no_mention()
    {
        var inbound = TeamsMessages.ToInbound(Activity("Hello", ConversationType.Personal, "personal-1"));

        Assert.NotNull(inbound);
        Assert.Equal("msg-1", inbound.MessageId);
        Assert.Equal("personal-1", inbound.ConversationId);
        Assert.Equal("Ann", inbound.AuthorName);
        Assert.Equal("Hello", inbound.Text);
        Assert.True(inbound.IsDirect);
        Assert.Empty(inbound.Files);
        Assert.Equal(ServiceUrl, inbound.ReplyAddress);
    }

    [Fact]
    public void A_channel_message_mentions_the_bot_and_keeps_the_thread_in_the_conversation_id()
    {
        var activity = Mention(Activity("<at>Bot</at> Hello there", ConversationType.Channel, "19:abc@thread.skype;messageid=123"), "bot-1", "Bot", "<at>Bot</at>");

        var inbound = TeamsMessages.ToInbound(activity);

        Assert.NotNull(inbound);
        Assert.Equal("19:abc@thread.skype;messageid=123", inbound.ConversationId);
        Assert.Equal("Hello there", inbound.Text);
        Assert.False(inbound.IsDirect);
    }

    [Fact]
    public void A_channel_message_without_a_mention_of_the_bot_is_ignored()
    {
        var inbound = TeamsMessages.ToInbound(Activity("Hello", ConversationType.Channel, "19:abc@thread.skype"));

        Assert.Null(inbound);
    }

    [Fact]
    public void A_mention_of_a_different_person_keeps_the_name_without_the_tags()
    {
        var activity = Mention(Activity("<at>Bot</at> <at>Ann</at> Hello", ConversationType.Channel, "19:abc@thread.skype"), "bot-1", "Bot", "<at>Bot</at>");
        Mention(activity, "user-2", "Ann", "<at>Ann</at>");

        var inbound = TeamsMessages.ToInbound(activity);

        Assert.NotNull(inbound);
        Assert.Equal("Ann Hello", inbound.Text);
    }

    [Fact]
    public void A_message_from_a_bot_is_ignored()
    {
        var inbound = TeamsMessages.ToInbound(Activity("Hello", ConversationType.Personal, "personal-1", fromId: "28:bot-9"));

        Assert.Null(inbound);
    }

    [Fact]
    public void A_message_from_the_recipient_itself_is_ignored()
    {
        var inbound = TeamsMessages.ToInbound(Activity("Hello", ConversationType.Personal, "personal-1", fromId: "bot-1"));

        Assert.Null(inbound);
    }

    [Fact]
    public async Task Verify_with_a_tenant_id_that_is_not_a_guid_throws_before_any_network_call()
    {
        var factory = new FailingFactory();
        var provider = new TeamsProvider(factory, NullLogger<TeamsProvider>.Instance);
        var credential = """{"clientId":"11111111-1111-1111-1111-111111111111","clientSecret":"secret","tenantId":"not-a-guid"}""";

        var error = await Assert.ThrowsAsync<InvalidRequestException>(() => provider.VerifyAsync(credential, CancellationToken.None));

        Assert.Equal("The tenant ID is not valid.", error.Message);
        Assert.False(factory.Called);
    }

    [Fact]
    public async Task Verify_with_a_client_id_that_is_not_a_guid_throws_before_any_network_call()
    {
        var factory = new FailingFactory();
        var provider = new TeamsProvider(factory, NullLogger<TeamsProvider>.Instance);
        var credential = """{"clientId":"not-a-guid","clientSecret":"secret","tenantId":"22222222-2222-2222-2222-222222222222"}""";

        var error = await Assert.ThrowsAsync<InvalidRequestException>(() => provider.VerifyAsync(credential, CancellationToken.None));

        Assert.Equal("The client ID is not valid.", error.Message);
        Assert.False(factory.Called);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("http://smba.trafficmanager.net/amer/")]
    [InlineData("smba.trafficmanager.net/amer/")]
    public void A_reply_address_that_is_not_https_is_refused(string? replyAddress)
    {
        Assert.Throws<InvalidOperationException>(() => TeamsProvider.ParseServiceUrl(replyAddress));
    }

    [Fact]
    public void An_https_reply_address_is_accepted()
    {
        Assert.Equal(new Uri(ServiceUrl), TeamsProvider.ParseServiceUrl(ServiceUrl));
    }

    [Fact]
    public async Task Verify_strips_braces_from_guid_values_before_the_token_request()
    {
        var handler = new RecordingHandler();
        var provider = new TeamsProvider(new RecordingFactory(handler), NullLogger<TeamsProvider>.Instance);
        var credential = """{"clientId":"{11111111-1111-1111-1111-111111111111}","clientSecret":"secret","tenantId":"{22222222-2222-2222-2222-222222222222}"}""";

        var error = await Assert.ThrowsAsync<InvalidRequestException>(() => provider.VerifyAsync(credential, CancellationToken.None));

        Assert.Equal("Microsoft did not accept these values. Check the client ID, the client secret and the tenant ID.", error.Message);
        Assert.Equal(new Uri("https://login.microsoftonline.com/22222222-2222-2222-2222-222222222222/oauth2/v2.0/token"), handler.RequestUri);
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest));
        }
    }

    private sealed class RecordingFactory(RecordingHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string? name) => new(handler, disposeHandler: false);
    }

    private sealed class FailingFactory : IHttpClientFactory
    {
        public bool Called { get; private set; }

        public HttpClient CreateClient(string? name)
        {
            Called = true;
            throw new InvalidOperationException("The test must not call the network.");
        }
    }
}
