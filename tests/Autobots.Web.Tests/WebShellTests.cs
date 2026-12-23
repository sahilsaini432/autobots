using System.Net;
using System.Text.RegularExpressions;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Autobots.Web.Tests;

public sealed partial class WebShellTests : IDisposable
{
    private readonly FakeApiClient _api = new();
    private readonly WebApplicationFactory<Program> _factory;

    public WebShellTests()
    {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.AddShellFakes();
                services.AddScoped<IApiClient>(_ => _api);
                services.AddScoped<IBotApiClient>(_ => new FakeBotApiClient());
            }));
    }

    public void Dispose() => _factory.Dispose();

    private HttpClient Client() => _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

    [Fact]
    public async Task Manifest_is_served_with_the_manifest_content_type()
    {
        using var response = await Client().GetAsync("/manifest.webmanifest", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/manifest+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("\"display\": \"standalone\"", body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/icons/icon-192.png")]
    [InlineData("/icons/icon-512.png")]
    [InlineData("/icons/icon-maskable-512.png")]
    public async Task Manifest_icons_are_served_as_png(string path)
    {
        using var response = await Client().GetAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Service_worker_is_served_as_javascript_at_the_root()
    {
        using var response = await Client().GetAsync("/sw.js", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("javascript", response.Content.Headers.ContentType?.MediaType, StringComparison.Ordinal);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("\"/offline\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Offline_page_needs_no_session_and_links_the_shell()
    {
        using var response = await Client().GetAsync("/offline", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("You are offline", body, StringComparison.Ordinal);
        Assert.Contains("/manifest.webmanifest", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sign_in_page_renders_a_form_with_an_antiforgery_token()
    {
        using var response = await Client().GetAsync("/sign-in", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("name=\"email\"", body, StringComparison.Ordinal);
        Assert.Contains("name=\"password\"", body, StringComparison.Ordinal);
        Assert.Contains("__RequestVerificationToken", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Home_without_a_session_redirects_to_sign_in()
    {
        using var response = await Client().GetAsync("/", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/sign-in", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Sign_in_passes_the_api_session_cookie_to_the_browser()
    {
        var client = Client();
        using var response = await PostFormAsync(client, "/sign-in", "/sign-in", new() { ["email"] = "a@example.com", ["password"] = "secret-pass" });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/", response.Headers.Location?.OriginalString);
        Assert.Contains(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith("fake-session=1", StringComparison.Ordinal));
        Assert.Equal(["sign-in a@example.com"], _api.Calls);
    }

    [Fact]
    public async Task Failed_sign_in_shows_the_error_and_keeps_the_email()
    {
        _api.SignInResult = new AuthResult(false, "The email or password is wrong.", []);
        using var response = await PostFormAsync(Client(), "/sign-in", "/sign-in", new() { ["email"] = "a@example.com", ["password"] = "bad" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("The email or password is wrong.", body, StringComparison.Ordinal);
        Assert.Contains("a@example.com", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sign_up_signs_in_after_the_account_exists()
    {
        using var response = await PostFormAsync(Client(), "/sign-up", "/sign-up", new() { ["name"] = "Ada", ["email"] = "ada@example.com", ["password"] = "secret-pass" });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(["sign-up ada@example.com", "sign-in ada@example.com"], _api.Calls);
    }

    [Fact]
    public async Task Sign_out_clears_the_session_and_returns_to_sign_in()
    {
        _api.Me = new AccountInfo(Guid.NewGuid(), "a@example.com", "Ada");
        using var response = await PostFormAsync(Client(), "/", "/sign-out", []);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/sign-in", response.Headers.Location?.OriginalString);
        Assert.Equal(["sign-out"], _api.Calls);
    }

    [Fact]
    public async Task The_top_bar_greets_the_person_and_shows_no_picker_without_spaces()
    {
        _api.Me = new AccountInfo(Guid.NewGuid(), "a@example.com", "Ada");
        using var response = await Client().GetAsync("/", TestContext.Current.CancellationToken);

        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("Hello Ada, your autobots are ready to rollout", body, StringComparison.Ordinal);
        Assert.DoesNotContain("<select", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Switcher_lists_space_names_and_never_shows_ids()
    {
        var first = new SpaceInfo(Guid.NewGuid(), "Home", "personal", "owner");
        var second = new SpaceInfo(Guid.NewGuid(), "Acme", "team", "member");
        _api.Me = new AccountInfo(Guid.NewGuid(), "a@example.com", "Ada");
        _api.Spaces = [first, second];
        using var response = await Client().GetAsync("/", TestContext.Current.CancellationToken);

        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains(">Home</option>", body, StringComparison.Ordinal);
        Assert.Contains(">Acme</option>", body, StringComparison.Ordinal);
        // The id is a form value. It must not appear as visible text.
        Assert.DoesNotContain($">{second.Id}<", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Switching_space_stores_the_choice_only_for_a_known_space()
    {
        var space = new SpaceInfo(Guid.NewGuid(), "Acme", "team", "member");
        _api.Spaces = [space];
        var client = Client();

        using var known = await PostFormAsync(client, "/sign-in", "/spaces/switch", new() { ["spaceId"] = space.Id.ToString() });
        using var unknown = await PostFormAsync(client, "/sign-in", "/spaces/switch", new() { ["spaceId"] = Guid.NewGuid().ToString() });

        Assert.Contains(known.Headers.GetValues("Set-Cookie"), c => c.Contains(space.Id.ToString(), StringComparison.Ordinal));
        Assert.False(unknown.Headers.Contains("Set-Cookie"));
    }

    /// <summary>Reads the antiforgery token and cookie from a page, then posts the form like a browser.</summary>
    private static async Task<HttpResponseMessage> PostFormAsync(HttpClient client, string tokenPage, string path, Dictionary<string, string> fields)
    {
        var token = await GetTokenAsync(client, tokenPage);
        fields["__RequestVerificationToken"] = token.Value;
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(fields) };
        request.Headers.Add("Cookie", token.Cookie);
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static async Task<(string Value, string Cookie)> GetTokenAsync(HttpClient client, string page)
    {
        // The home page needs a session, so a signed-out test reads the token from the sign-in page.
        using var response = await client.GetAsync(page == "/" ? "/sign-in" : page, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var value = TokenPattern().Match(body).Groups[1].Value;
        var cookie = response.Headers.GetValues("Set-Cookie").First(c => c.Contains(".AspNetCore.Antiforgery", StringComparison.Ordinal)).Split(';')[0];
        return (value, cookie);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();
}
