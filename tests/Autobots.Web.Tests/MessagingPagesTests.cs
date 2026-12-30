using System.Net;
using System.Text.RegularExpressions;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Autobots.Web.Tests;

/// <summary>A fake messaging API for the web tests. It keeps connections in memory and records the calls.</summary>
internal sealed class FakeMessagingApiClient : IMessagingApiClient
{
    public List<MessagingConnectionInfo> Connections { get; } = [];

    public List<string> Calls { get; } = [];

    public string? ConnectError { get; set; }
    public MessagingNotificationsInfo Notifications { get; set; } = new(null, []);

    public Task<MessagingNotificationsInfo> NotificationsAsync(Guid spaceId, Guid botId, string provider, CancellationToken cancellationToken) =>
        Task.FromResult(Notifications);

    public Task<MessagingResult> SetNotificationsAsync(Guid spaceId, Guid botId, string provider, Guid? threadId, CancellationToken cancellationToken)
    {
        Calls.Add($"notifications {provider} {threadId}");
        return Task.FromResult(new MessagingResult(true, null));
    }

    public Task<IReadOnlyList<MessagingAppInfo>> AppsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<MessagingAppInfo>>(
        [
            new MessagingAppInfo("discord", "Discord", "Copy the token from the developer portal.", [new MessagingFieldInfo("token", "Bot token", true)]),
            new MessagingAppInfo("teams", "Microsoft Teams", "Copy the client ID, client secret and tenant ID from the app registration.", [
                new MessagingFieldInfo("clientId", "Client ID", false),
                new MessagingFieldInfo("clientSecret", "Client secret", true),
                new MessagingFieldInfo("tenantId", "Tenant ID", false),
            ]),
            new MessagingAppInfo("github", "GitHub", "Connect a bot account.", [
                new("token", "Personal access token", true),
                new("webhookSecret", "Webhook secret", true),
                new("apiUrl", "Enterprise API URL", false, true),
            ], "/api/bots/{botId}/messaging/github/webhook", "Select Issues and Issue comments."),
        ]);

    public Task<IReadOnlyList<MessagingConnectionInfo>> ConnectionsAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<MessagingConnectionInfo>>(Connections.ToList());

    public Task<MessagingResult> ConnectAsync(Guid spaceId, Guid botId, string provider, IReadOnlyDictionary<string, string> fields, CancellationToken cancellationToken)
    {
        Calls.Add($"connect {provider} {string.Join(", ", fields.Select(pair => $"{pair.Key}={pair.Value}"))}");
        if (ConnectError is not null)
        {
            return Task.FromResult(new MessagingResult(false, ConnectError));
        }

        Connections.Add(new MessagingConnectionInfo(provider, "Discord", "TestBot"));
        return Task.FromResult(new MessagingResult(true, null));
    }

    public Task<MessagingResult> DisconnectAsync(Guid spaceId, Guid botId, string provider, CancellationToken cancellationToken)
    {
        Calls.Add($"disconnect {provider}");
        Connections.Clear();
        return Task.FromResult(new MessagingResult(true, null));
    }
}

public sealed partial class MessagingPagesTests : IDisposable
{
    private readonly FakeApiClient _api = new()
    {
        Me = new AccountInfo(Guid.NewGuid(), "a@example.com", "Ada"),
        Spaces = [new SpaceInfo(Guid.NewGuid(), "Home", "personal", "owner")],
    };

    private readonly FakeBotApiClient _bots = new();
    private readonly FakeMessagingApiClient _messaging = new();
    private readonly WebApplicationFactory<Program> _factory;
    private readonly BotInfo _bot = new(Guid.NewGuid(), "Helper", "", "", "blue");

    public MessagingPagesTests()
    {
        _bots.Bots.Add(_bot);
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.AddShellFakes();
                services.AddScoped<IApiClient>(_ => _api);
                services.AddScoped<IBotApiClient>(_ => _bots);
                services.AddScoped<IMessagingApiClient>(_ => _messaging);
            }));
    }

    public void Dispose() => _factory.Dispose();

    private HttpClient Client() => _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

    private static async Task<string> BodyAsync(HttpResponseMessage response) =>
        await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

    [Fact]
    public async Task The_page_shows_the_app_with_a_hidden_token_field_and_never_the_token()
    {
        using var response = await Client().GetAsync($"/bots/{_bot.Id}/messaging", TestContext.Current.CancellationToken);

        var body = await BodyAsync(response);
        Assert.Contains("Discord", body, StringComparison.Ordinal);
        Assert.Contains("type=\"password\"", body, StringComparison.Ordinal);
        Assert.Contains("Connect", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Disconnect", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Connecting_sends_the_token_to_the_api_and_the_page_then_shows_the_bot_name()
    {
        using var saved = await PostFormAsync($"/bots/{_bot.Id}/messaging", $"/bots/{_bot.Id}/messaging/discord", new() { ["fields[token]"] = " fake-token " });

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal("connect discord token=fake-token", Assert.Single(_messaging.Calls));
        using var page = await Client().GetAsync($"/bots/{_bot.Id}/messaging", TestContext.Current.CancellationToken);
        var body = await BodyAsync(page);
        Assert.Contains("Connected as TestBot.", body, StringComparison.Ordinal);
        Assert.DoesNotContain("fake-token", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refused_token_shows_the_error()
    {
        _messaging.ConnectError = "Discord did not accept this bot token.";

        using var response = await PostFormAsync($"/bots/{_bot.Id}/messaging", $"/bots/{_bot.Id}/messaging/discord", new() { ["fields[token]"] = "x" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Discord did not accept this bot token.", await BodyAsync(response), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_page_shows_the_three_Teams_fields_with_the_secret_as_a_password()
    {
        using var response = await Client().GetAsync($"/bots/{_bot.Id}/messaging", TestContext.Current.CancellationToken);

        var body = await BodyAsync(response);
        Assert.Contains("Microsoft Teams", body, StringComparison.Ordinal);
        Assert.Contains("Client ID", body, StringComparison.Ordinal);
        Assert.Contains("Client secret", body, StringComparison.Ordinal);
        Assert.Contains("Tenant ID", body, StringComparison.Ordinal);
        Assert.Contains("type=\"text\" name=\"fields[clientId]\"", body, StringComparison.Ordinal);
        Assert.Contains("type=\"password\" name=\"fields[clientSecret]\"", body, StringComparison.Ordinal);
        Assert.Contains("type=\"text\" name=\"fields[tenantId]\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refused_Teams_connection_shows_the_client_id_again_without_the_client_secret()
    {
        _messaging.ConnectError = "Microsoft Teams did not accept these values.";

        using var response = await PostFormAsync(
            $"/bots/{_bot.Id}/messaging",
            $"/bots/{_bot.Id}/messaging/teams",
            new() { ["fields[clientId]"] = " fake-client-id ", ["fields[clientSecret]"] = "fake-client-secret", ["fields[tenantId]"] = "fake-tenant-id" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await BodyAsync(response);
        Assert.Contains("Microsoft Teams did not accept these values.", body, StringComparison.Ordinal);
        Assert.Matches("<details class=\"settings-card\" name=\"messaging-apps\" open=\"open\">\\s*<summary>[^\\n]*Microsoft Teams", body);
        Assert.Contains("value=\"fake-client-id\"", body, StringComparison.Ordinal);
        Assert.Contains("value=\"fake-tenant-id\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("fake-client-secret", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Disconnecting_calls_the_api_and_an_unknown_bot_is_not_found()
    {
        _messaging.Connections.Add(new MessagingConnectionInfo("discord", "Discord", "TestBot"));

        using var response = await PostFormAsync($"/bots/{_bot.Id}/messaging", $"/bots/{_bot.Id}/messaging/discord/disconnect", []);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("disconnect discord", Assert.Single(_messaging.Calls));
        using var missing = await Client().GetAsync($"/bots/{Guid.NewGuid()}/messaging", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task GitHub_setup_shows_the_webhook_and_keeps_Enterprise_optional()
    {
        _messaging.Connections.Add(new MessagingConnectionInfo("github", "GitHub", "TestBot"));
        using var response = await Client().GetAsync($"/bots/{_bot.Id}/messaging", TestContext.Current.CancellationToken);
        var body = await BodyAsync(response);

        Assert.Contains($"http://localhost/api/bots/{_bot.Id}/messaging/github/webhook", body, StringComparison.Ordinal);
        Assert.Contains("<summary>Advanced</summary>", body, StringComparison.Ordinal);
        Assert.Matches("name=\"fields\\[apiUrl\\]\"[^>]*>", body);
        Assert.DoesNotMatch("name=\"fields\\[apiUrl\\]\"[^>]*required", body);
        Assert.Contains("Select Issues and Issue comments.", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_person_can_choose_a_direct_chat_for_notifications()
    {
        var threadId = Guid.NewGuid();
        _messaging.Connections.Add(new MessagingConnectionInfo("discord", "Discord", "TestBot"));
        _messaging.Notifications = new(null, [new(threadId, "Test user")]);

        using var response = await PostFormAsync($"/bots/{_bot.Id}/messaging", $"/bots/{_bot.Id}/messaging/discord/notifications",
            new() { ["threadId"] = threadId.ToString() });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal($"notifications discord {threadId}", Assert.Single(_messaging.Calls));
    }

    private async Task<HttpResponseMessage> PostFormAsync(string tokenPage, string path, Dictionary<string, string> fields)
    {
        var client = Client();
        using var page = await client.GetAsync(tokenPage, TestContext.Current.CancellationToken);
        var body = await BodyAsync(page);
        fields["__RequestVerificationToken"] = TokenPattern().Match(body).Groups[1].Value;
        var cookie = page.Headers.GetValues("Set-Cookie").First(c => c.Contains(".AspNetCore.Antiforgery", StringComparison.Ordinal)).Split(';')[0];
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(fields) };
        request.Headers.Add("Cookie", cookie);
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();
}
