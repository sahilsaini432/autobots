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
    public async Task The_page_lists_integrations_and_the_catalog_and_shows_no_ids()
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
    public async Task The_add_form_offers_the_four_auth_modes_and_the_detail_page_lists_the_bots()
    {
        var form = await BodyAsync(await Client().GetAsync("/integrations/new", TestContext.Current.CancellationToken));
        foreach (var mode in new[] { "none", "bearer", "header", "oauth" })
        {
            Assert.Contains($"data-value=\"{mode}\"", form, StringComparison.Ordinal);
        }

        Assert.Contains("name=\"oauthClientId\"", form, StringComparison.Ordinal);

        var integration = Add(_bot.Id);
        var detail = await BodyAsync(await Client().GetAsync($"/integrations/{integration.Id}", TestContext.Current.CancellationToken));
        Assert.Contains("Helper", detail, StringComparison.Ordinal);
        Assert.Matches($"value=\"{_bot.Id}\"[^>]*checked", detail);
        Assert.Contains("Bots that use this integration lose its tools.", detail, StringComparison.Ordinal);
        using var missing = await Client().GetAsync($"/integrations/{Guid.NewGuid()}", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Theory]
    [InlineData("bearer", "abc", null, null, "Authorization", "Bearer abc")]
    [InlineData("header", null, "X-Api-Key", "k1", "X-Api-Key", "k1")]
    [InlineData(null, "abc", null, null, "Authorization", "Bearer abc")]
    public async Task The_client_sends_the_header_of_the_chosen_auth_mode(string? mode, string? token, string? headerName, string? headerValue, string expectedName, string expectedValue)
    {
        string? body = null;
        var handler = new RecordingHandler(b => body = b);
        var client = new IntegrationApiClient(new HttpClient(handler) { BaseAddress = new Uri("http://api") }, new Microsoft.AspNetCore.Http.HttpContextAccessor());

        await client.CreateAsync(Guid.NewGuid(), new IntegrationInput(null, "S", "https://e.com/mcp", token, mode, headerName, headerValue), TestContext.Current.CancellationToken);

        var headers = Autobots.Serialization.Json.Parse(body!)["headers"]!;
        Assert.Equal(expectedValue, (string?)headers[expectedName]);
    }

    [Fact]
    public async Task An_oauth_client_goes_to_the_api_only_in_oauth_mode()
    {
        string? body = null;
        var client = new IntegrationApiClient(new HttpClient(new RecordingHandler(b => body = b)) { BaseAddress = new Uri("http://api") }, new Microsoft.AspNetCore.Http.HttpContextAccessor());

        await client.CreateAsync(Guid.NewGuid(), new IntegrationInput(null, "S", "https://e.com/mcp", null, "oauth", null, null, "id-1", "secret-1"), TestContext.Current.CancellationToken);
        var sent = Autobots.Serialization.Json.Parse(body!);
        Assert.Equal("id-1", (string?)sent["oauthClientId"]);
        Assert.Equal("secret-1", (string?)sent["oauthClientSecret"]);

        await client.CreateAsync(Guid.NewGuid(), new IntegrationInput(null, "S", "https://e.com/mcp", null, "none", null, null, "id-1", "secret-1"), TestContext.Current.CancellationToken);
        var none = Autobots.Serialization.Json.Parse(body!)["oauthClientId"];
        Assert.True(none is null || none.Type == Newtonsoft.Json.Linq.JTokenType.Null);
    }

    private sealed class RecordingHandler(Action<string> record) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            record(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(HttpStatusCode.Created) { Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json") };
        }
    }

    [Fact]
    public async Task Search_by_domain_shows_only_when_the_host_sets_it_up_and_a_result_prefills_the_form()
    {
        Assert.DoesNotContain("Search by domain", await BodyAsync(await Client().GetAsync("/integrations", TestContext.Current.CancellationToken)), StringComparison.Ordinal);
        using var off = await Client().GetAsync("/integrations/search?q=example.com", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, off.StatusCode);

        _integrations.DomainSearch = true;
        Assert.Contains("Search by domain", await BodyAsync(await Client().GetAsync("/integrations", TestContext.Current.CancellationToken)), StringComparison.Ordinal);
        var results = await BodyAsync(await Client().GetAsync("/integrations/search?q=example.com", TestContext.Current.CancellationToken));
        Assert.Contains("type=mcp&amp;name=Example&amp;url=https%3A%2F%2Fexample.com%2Fmcp&amp;authMode=header&amp;headerName=X-Key", results, StringComparison.Ordinal);
        Assert.Contains("type=openapi&amp;name=Example&amp;url=https%3A%2F%2Fexample.com%2Fo.json", results, StringComparison.Ordinal);
        var spec = await BodyAsync(await Client().GetAsync("/integrations/new?type=openapi&url=https%3A%2F%2Fexample.com%2Fo.json", TestContext.Current.CancellationToken));
        Assert.Contains("Add an OpenAPI source", spec, StringComparison.Ordinal);
        Assert.DoesNotContain("data-value=\"oauth\"", spec, StringComparison.Ordinal);

        var form = await BodyAsync(await Client().GetAsync("/integrations/new?name=Example&url=https%3A%2F%2Fexample.com%2Fmcp&authMode=header&headerName=X-Key", TestContext.Current.CancellationToken));
        Assert.Contains("value=\"https://example.com/mcp\"", form, StringComparison.Ordinal);
        Assert.Contains("value=\"X-Key\"", form, StringComparison.Ordinal);
        Assert.Contains("data-value=\"header\"", form, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_import_page_shows_what_was_added_and_what_was_left_out_or_the_error()
    {
        Assert.Contains("From GitHub", await BodyAsync(await Client().GetAsync("/integrations", TestContext.Current.CancellationToken)), StringComparison.Ordinal);
        using var ok = await PostFormAsync("/integrations/import", new KeyValuePair<string, string>("source", "acme/kit"));
        var page = await BodyAsync(ok);
        Assert.Contains("Skills added: greeter", page, StringComparison.Ordinal);
        Assert.Contains("Servers added: remote", page, StringComparison.Ordinal);
        Assert.Contains("The server local has no address and no command.", page, StringComparison.Ordinal);
        Assert.Contains("import acme/kit", _integrations.Calls);

        using var bad = await PostFormAsync("/integrations/import", new KeyValuePair<string, string>("source", "bad/repo"));
        var failed = await BodyAsync(bad);
        Assert.Contains("was not found", failed, StringComparison.Ordinal);
        Assert.Contains("value=\"bad/repo\"", failed, StringComparison.Ordinal);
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
    public async Task The_computer_form_sends_the_program_arguments_and_environment()
    {
        var form = await BodyAsync(await Client().GetAsync("/integrations/new?type=computer", TestContext.Current.CancellationToken));
        Assert.Contains("Add an MCP server for the computer", form, StringComparison.Ordinal);
        Assert.Contains("name=\"command\"", form, StringComparison.Ordinal);
        Assert.Contains("npx -y @playwright/mcp@latest", form, StringComparison.Ordinal);
        Assert.Contains("name=\"environment\"", form, StringComparison.Ordinal);
        Assert.Contains("API_KEY=...", form, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"url\"", form, StringComparison.Ordinal);
        Assert.DoesNotContain("Authentication", form, StringComparison.Ordinal);

        using var added = await PostFormAsync("/integrations", new("name", " Browser "), new("command", "npx -y @playwright/mcp@latest"), new("environment", "API_KEY=secret-1\nTOKEN=a=b"), new("type", "computer"));
        Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);
        Assert.Equal("create Browser computer npx -y @playwright/mcp@latest API_KEY=secret-1,TOKEN=a=b", Assert.Single(_integrations.Calls));

        var list = await BodyAsync(await Client().GetAsync("/integrations", TestContext.Current.CancellationToken));
        Assert.Contains("href=\"/integrations/new?type=computer\"", list, StringComparison.Ordinal);
        Assert.Contains("On the computer of the bot", list, StringComparison.Ordinal);
        var computer = Assert.Single(_integrations.Integrations);
        var detail = await BodyAsync(await Client().GetAsync($"/integrations/{computer.Id}", TestContext.Current.CancellationToken));
        Assert.Contains("On the computer of the bot", detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_computer_add_keeps_name_and_command_and_hides_environment()
    {
        _integrations.CreateError = "An integration with this name exists.";
        using var failed = await PostFormAsync("/integrations", new("name", "Keep me"), new("command", "npx -y @playwright/mcp@latest"), new("environment", "API_KEY=top-secret"), new("type", "computer"));

        Assert.Equal(HttpStatusCode.OK, failed.StatusCode);
        var body = await BodyAsync(failed);
        Assert.Contains("name exists", body, StringComparison.Ordinal);
        Assert.Contains("Keep me", body, StringComparison.Ordinal);
        Assert.Contains("value=\"npx -y @playwright/mcp@latest\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("top-secret", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_computer_command_with_an_unclosed_quote_shows_an_error_and_hides_environment()
    {
        using var failed = await PostFormAsync("/integrations", new("name", "Keep me"), new("command", "npx \"open"), new("environment", "API_KEY=top-secret"), new("type", "computer"));

        Assert.Equal(HttpStatusCode.OK, failed.StatusCode);
        var body = await BodyAsync(failed);
        Assert.Contains("The command has a quote without an end.", body, StringComparison.Ordinal);
        Assert.Contains("Keep me", body, StringComparison.Ordinal);
        Assert.Contains("npx", body, StringComparison.Ordinal);
        Assert.DoesNotContain("top-secret", body, StringComparison.Ordinal);
        Assert.Empty(_integrations.Calls);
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
