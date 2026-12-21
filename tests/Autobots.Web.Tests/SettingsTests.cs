using System.Net;
using System.Text.RegularExpressions;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Autobots.Web.Tests;

public sealed partial class SettingsTests : IDisposable
{
    private readonly FakeApiClient _api = new() { Me = new AccountInfo(Guid.NewGuid(), "a@example.com", "Ada"), Spaces = [new SpaceInfo(Guid.NewGuid(), "Home", "personal", "owner")] };
    private readonly FakeSecurityApi _security = new();
    private readonly FakeBotApiClient _bots = new();
    private readonly FakeChatApiClient _chats = new();
    private readonly FakeComputerApiClient _computers = new();
    private readonly WebApplicationFactory<Program> _factory;

    public SettingsTests()
    {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.AddShellFakes();
                services.AddScoped<IApiClient>(_ => _api);
                services.AddScoped<IComputerApiClient>(_ => _computers);
                services.AddScoped<IBotApiClient>(_ => _bots);
                services.AddScoped<IChatApiClient>(_ => _chats);
                services.AddScoped<INotificationApiClient>(_ => new FakeNotificationApiClient());
                services.AddScoped<ISecurityApi>(_ => _security);
            }));
    }

    public void Dispose() => _factory.Dispose();

    private HttpClient Client() => _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

    [Fact]
    public async Task Settings_without_a_session_redirects_to_sign_in()
    {
        _api.Me = null;
        using var response = await Client().GetAsync("/settings", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/sign-in", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Settings_lists_keys_by_prefix_and_passkeys_by_name_and_hides_ids()
    {
        var key = new ApiKeyItem(Guid.NewGuid(), "Laptop", "ab_Xy12", DateTimeOffset.UtcNow, null, null);
        var revoked = new ApiKeyItem(Guid.NewGuid(), "Old", "ab_Zz99", DateTimeOffset.UtcNow, null, DateTimeOffset.UtcNow);
        _security.Keys = [key, revoked];
        _security.Passkeys = [new PasskeyItem("cred-id-1", "Phone", DateTimeOffset.UtcNow)];
        using var response = await Client().GetAsync("/settings", TestContext.Current.CancellationToken);

        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("Laptop", body, StringComparison.Ordinal);
        Assert.Contains("ab_Xy12...", body, StringComparison.Ordinal);
        Assert.Contains("Phone", body, StringComparison.Ordinal);
        Assert.DoesNotContain($">{key.Id}<", body, StringComparison.Ordinal);
        // A revoked key has no revoke button. Only the active key and the passkey have a form that names them.
        Assert.Contains($"/settings/api-keys/{key.Id}/revoke", body, StringComparison.Ordinal);
        Assert.DoesNotContain($"/settings/api-keys/{revoked.Id}/revoke", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_settings_nav_lists_only_the_sections_the_host_supports()
    {
        using var without = await Client().GetAsync("/settings", TestContext.Current.CancellationToken);
        var page = await without.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("href=\"/settings/models\"", page, StringComparison.Ordinal);
        Assert.Contains("href=\"/settings/memory\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"/settings/computers\"", page, StringComparison.Ordinal);

        _computers.Settings = new ComputerSettingsInfo("docker", [new("docker", "Docker"), new("e2b", "Cloud")]);
        using var with = await Client().GetAsync("/settings/computers", TestContext.Current.CancellationToken);
        page = await with.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("href=\"/settings/computers\" aria-current=\"page\"", page, StringComparison.Ordinal);
        Assert.Contains("data-value=\"e2b\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_sidebar_lists_each_bot_with_its_newest_chat()
    {
        var bot = new BotInfo(Guid.NewGuid(), "Researcher", "", "", "blue");
        _bots.Bots.Add(bot);
        _chats.BotId = bot.Id;
        using var response = await Client().GetAsync("/settings", TestContext.Current.CancellationToken);

        var page = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains($"class=\"bot-entry c-blue\" data-bot-id=\"{bot.Id}\"", page, StringComparison.Ordinal);
        Assert.Contains($"href=\"/chats/{_chats.ThreadId}\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Creating_a_key_shows_the_secret_once_and_stops_caches_keeping_it()
    {
        _security.Created = new NewApiKey(Guid.NewGuid(), "CLI", "ab_SECRET-VALUE");
        using var create = await PostFormAsync(Client(), "/settings", "/settings/api-keys", new() { ["name"] = "CLI" });

        var body = await create.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("ab_SECRET-VALUE", body, StringComparison.Ordinal);
        Assert.True(create.Headers.CacheControl?.NoStore);
        Assert.Equal(["create-key CLI"], _security.Calls);

        using var again = await Client().GetAsync("/settings", TestContext.Current.CancellationToken);
        Assert.DoesNotContain("ab_SECRET-VALUE", await again.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refused_key_name_shows_an_error()
    {
        using var create = await PostFormAsync(Client(), "/settings", "/settings/api-keys", new() { ["name"] = " " });

        var body = await create.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("Enter a name", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Revoking_a_key_calls_the_api_and_returns_to_settings()
    {
        var id = Guid.NewGuid();
        using var response = await PostFormAsync(Client(), "/settings", $"/settings/api-keys/{id}/revoke", []);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/settings", response.Headers.Location?.OriginalString);
        Assert.Equal([$"revoke-key {id}"], _security.Calls);
    }

    [Fact]
    public async Task Passkey_sign_in_passes_the_api_cookies_to_the_browser()
    {
        var client = Client();
        using var options = await PostFormAsync(client, "/sign-in", "/passkeys/request-options", []);
        using var signIn = await PostFormAsync(client, "/sign-in", "/passkeys/sign-in", new() { ["credential"] = "{}" });

        Assert.Equal(HttpStatusCode.OK, options.StatusCode);
        Assert.Contains(options.Headers.GetValues("Set-Cookie"), c => c.StartsWith("fake-state=1", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.NoContent, signIn.StatusCode);
        Assert.Contains(signIn.Headers.GetValues("Set-Cookie"), c => c.StartsWith("fake-session=1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Passkey_registration_passes_the_name_and_rejects_an_empty_credential()
    {
        var client = Client();
        using var empty = await PostFormAsync(client, "/settings", "/passkeys/register", new() { ["name"] = "Phone" });
        using var saved = await PostFormAsync(client, "/settings", "/passkeys/register", new() { ["credential"] = "{}", ["name"] = "Phone" });

        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Equal(HttpStatusCode.Created, saved.StatusCode);
        Assert.Equal(["register-passkey Phone"], _security.Calls);
    }

    [Fact]
    public async Task Sign_in_page_offers_a_passkey_button()
    {
        using var response = await Client().GetAsync("/sign-in", TestContext.Current.CancellationToken);

        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("id=\"passkey-sign-in\"", body, StringComparison.Ordinal);
    }

    private static async Task<HttpResponseMessage> PostFormAsync(HttpClient client, string tokenPage, string path, Dictionary<string, string> fields)
    {
        using var page = await client.GetAsync(tokenPage == "/settings" ? "/sign-in" : tokenPage, TestContext.Current.CancellationToken);
        var html = await page.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        fields["__RequestVerificationToken"] = TokenPattern().Match(html).Groups[1].Value;
        var cookie = page.Headers.GetValues("Set-Cookie").First(c => c.Contains(".AspNetCore.Antiforgery", StringComparison.Ordinal)).Split(';')[0];
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(fields) };
        request.Headers.Add("Cookie", cookie);
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();
}
