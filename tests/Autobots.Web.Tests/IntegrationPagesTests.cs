using System.Net;
using System.Text.RegularExpressions;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Autobots.Web.Tests;

public sealed partial class IntegrationPagesTests : IDisposable
{
    private readonly FakeApiClient _api = new()
    {
        Me = new AccountInfo(Guid.NewGuid(), "a@example.com", "Ada"),
        Spaces = [new SpaceInfo(Guid.NewGuid(), "Home", "personal", "owner")],
    };

    private readonly FakeBotApiClient _bots = new();
    private readonly FakeIntegrationApiClient _integrations = new();
    private readonly WebApplicationFactory<Program> _factory;
    private readonly BotInfo _bot = new(Guid.NewGuid(), "Helper", "", "", "blue");

    public IntegrationPagesTests()
    {
        _bots.Bots.Add(_bot);
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.AddShellFakes();
                services.AddScoped<IApiClient>(_ => _api);
                services.AddScoped<IBotApiClient>(_ => _bots);
                services.AddScoped<IIntegrationApiClient>(_ => _integrations);
            }));
    }

    public void Dispose() => _factory.Dispose();

    private HttpClient Client() => _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

    private static async Task<string> BodyAsync(HttpResponseMessage response) =>
        await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

    private IntegrationInfo Add(params Guid[] botIds)
    {
        var integration = new IntegrationInfo(Guid.NewGuid(), "Demo", "http", "https://example.com/mcp", null, false, botIds);
        _integrations.Integrations.Add(integration);
        return integration;
    }

    [Fact]
    public async Task The_page_lists_integrations_with_the_bots_that_use_them_and_shows_no_ids()
    {
        var integration = Add(_bot.Id);
        using var response = await Client().GetAsync("/integrations", TestContext.Current.CancellationToken);

        var body = await BodyAsync(response);
        Assert.Contains("Demo", body, StringComparison.Ordinal);
        Assert.Contains("https://example.com/mcp", body, StringComparison.Ordinal);
        Assert.Contains("Notion", body, StringComparison.Ordinal);
        Assert.Contains("Find an integration", body, StringComparison.Ordinal);
        Assert.Contains("Context7", body, StringComparison.Ordinal);
        Assert.Contains("data-search=\"Context7 Current library documentation.\"", body, StringComparison.Ordinal);
        Assert.Matches($"value=\"{_bot.Id}\"[^>]*checked", body);
        Assert.DoesNotContain($">{integration.Id}<", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Adding_calls_the_api_and_a_failed_add_keeps_the_input_but_not_the_token()
    {
        using var added = await PostFormAsync("/integrations", new("name", " Demo "), new("url", "https://example.com/mcp"), new("accessToken", "t0ken"));
        Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);
        Assert.Equal("create  Demo https://example.com/mcp t0ken", Assert.Single(_integrations.Calls));

        _integrations.CreateError = "An integration with this name exists.";
        using var failed = await PostFormAsync("/integrations", new("name", "Keep me"), new("url", "https://example.com/other"), new("accessToken", "t0ken"));
        Assert.Equal(HttpStatusCode.OK, failed.StatusCode);
        var body = await BodyAsync(failed);
        Assert.Contains("name exists", body, StringComparison.Ordinal);
        Assert.Contains("Keep me", body, StringComparison.Ordinal);
        Assert.DoesNotContain("t0ken", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_test_shows_the_tools_or_sends_the_person_to_the_page_that_allows_the_access()
    {
        var integration = Add();

        using var ok = await PostFormAsync($"/integrations/{integration.Id}/test");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Contains("Tools: echo", await BodyAsync(ok), StringComparison.Ordinal);

        _integrations.TestResult = new IntegrationTestInfo("needs-auth", "https://auth.example.com/authorize?x=1", [], null);
        using var auth = await PostFormAsync($"/integrations/{integration.Id}/test");
        Assert.Equal(HttpStatusCode.Redirect, auth.StatusCode);
        Assert.Equal("https://auth.example.com/authorize?x=1", auth.Headers.Location?.OriginalString);

        _integrations.TestResult = new IntegrationTestInfo("error", null, [], "The server did not answer in time.");
        using var failed = await PostFormAsync($"/integrations/{integration.Id}/test");
        Assert.Contains("did not answer in time", await BodyAsync(failed), StringComparison.Ordinal);

        using var missing = await PostFormAsync($"/integrations/{Guid.NewGuid()}/test");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task The_callback_passes_the_code_on_and_a_refusal_shows_a_message()
    {
        var integration = Add();

        using var done = await Client().GetAsync($"/integrations/{integration.Id}/oauth/callback?code=abc&state=s", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        Assert.Contains($"oauth {integration.Id} abc", _integrations.Calls);
        Assert.Contains("Access allowed", await BodyAsync(done), StringComparison.Ordinal);

        using var refused = await Client().GetAsync($"/integrations/{integration.Id}/oauth/callback?error=access_denied", TestContext.Current.CancellationToken);
        Assert.Contains("not allowed", await BodyAsync(refused), StringComparison.Ordinal);
        Assert.Single(_integrations.Calls, c => c.StartsWith("oauth", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Saving_the_bots_attaches_and_detaches_only_what_changed_and_a_delete_removes_the_integration()
    {
        var other = new BotInfo(Guid.NewGuid(), "Other", "", "", "red");
        _bots.Bots.Add(other);
        var integration = Add(_bot.Id);

        using var saved = await PostFormAsync($"/integrations/{integration.Id}/bots", new KeyValuePair<string, string>("botIds", other.Id.ToString()));

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal(
            new[] { $"attach {_bot.Id} {integration.Id} False", $"attach {other.Id} {integration.Id} True" }.Order(),
            _integrations.Calls.Where(c => c.StartsWith("attach", StringComparison.Ordinal)).Order());

        using var deleted = await PostFormAsync($"/integrations/{integration.Id}/delete");
        Assert.Equal(HttpStatusCode.Redirect, deleted.StatusCode);
        Assert.Empty(_integrations.Integrations);
    }

    [Fact]
    public async Task The_page_sends_a_signed_out_visitor_to_sign_in()
    {
        _api.Me = null;
        using var response = await Client().GetAsync("/integrations", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/sign-in", response.Headers.Location?.OriginalString);
    }

    private async Task<HttpResponseMessage> PostFormAsync(string path, params KeyValuePair<string, string>[] input)
    {
        List<KeyValuePair<string, string>> fields = [.. input];
        var client = Client();
        using var page = await client.GetAsync("/integrations", TestContext.Current.CancellationToken);
        var body = await BodyAsync(page);
        fields.Add(new("__RequestVerificationToken", TokenPattern().Match(body).Groups[1].Value));
        var cookie = page.Headers.GetValues("Set-Cookie").First(c => c.Contains(".AspNetCore.Antiforgery", StringComparison.Ordinal)).Split(';')[0];
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(fields) };
        request.Headers.Add("Cookie", cookie);
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();
}
