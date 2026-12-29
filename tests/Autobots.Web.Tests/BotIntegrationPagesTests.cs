using System.Net;
using System.Text.RegularExpressions;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Autobots.Web.Tests;

public sealed partial class BotIntegrationPagesTests : IDisposable
{
    private readonly FakeApiClient _api = new()
    {
        Me = new AccountInfo(Guid.NewGuid(), "a@example.com", "Ada"),
        Spaces = [new SpaceInfo(Guid.NewGuid(), "Home", "personal", "owner")],
    };

    private readonly FakeBotApiClient _bots = new();
    private readonly FakeIntegrationApiClient _integrations = new();
    private readonly WebApplicationFactory<Program> _factory;
    private readonly Guid _botId = Guid.NewGuid();

    public BotIntegrationPagesTests()
    {
        _bots.Bots.Add(new BotInfo(_botId, "Helper", "", "", "blue"));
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

    private IntegrationInfo Add(string name, string transport, string? url, params Guid[] botIds)
    {
        var integration = new IntegrationInfo(Guid.NewGuid(), name, transport, url, null, false, botIds);
        _integrations.Integrations.Add(integration);
        return integration;
    }

    [Fact]
    public async Task The_settings_page_shows_a_switch_for_each_integration_with_its_state()
    {
        var on = Add("Remote", "http", "https://example.com/mcp", _botId);
        var off = Add("On computer", "computer", null);

        using var response = await Client().GetAsync($"/bots/{_botId}", TestContext.Current.CancellationToken);

        var body = await BodyAsync(response);
        Assert.Contains("MCP servers", body, StringComparison.Ordinal);
        Assert.Contains("https://example.com/mcp", body, StringComparison.Ordinal);
        Assert.Contains("On the computer of the bot", body, StringComparison.Ordinal);
        Assert.Contains("name=\"integrationsShown\" value=\"true\"", body, StringComparison.Ordinal);
        Assert.Contains($"name=\"integrationIds\" value=\"{on.Id}\" checked=\"checked\"", body, StringComparison.Ordinal);
        Assert.Contains($"name=\"integrationIds\" value=\"{off.Id}\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain($"value=\"{off.Id}\" checked", body, StringComparison.Ordinal);
        Assert.Contains("href=\"/integrations\"", body, StringComparison.Ordinal);
        Assert.Contains("Add an integration", body, StringComparison.Ordinal);
        var text = TagPattern().Replace(body, " ");
        foreach (var integration in _integrations.Integrations)
        {
            Assert.DoesNotContain(integration.Id.ToString(), text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task The_block_uses_the_integrations_title_when_the_list_has_a_source()
    {
        Add("Remote", "http", "https://example.com/mcp", _botId);
        Add("Spec", "openapi", "https://example.com/openapi.json");

        using var response = await Client().GetAsync($"/bots/{_botId}", TestContext.Current.CancellationToken);

        var body = await BodyAsync(response);
        Assert.Contains("<span>Integrations</span>", body, StringComparison.Ordinal);
        Assert.DoesNotContain("MCP servers", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_save_changes_only_the_integration_that_changed()
    {
        var keep = Add("Keep", "http", "https://example.com/keep", _botId);
        var drop = Add("Drop", "http", "https://example.com/drop", _botId);

        using var response = await PostFormAsync($"/bots/{_botId}", $"/bots/{_botId}", new()
        {
            ["section"] = "integrations",
            ["integrationsShown"] = "true",
            ["integrationIds"] = keep.Id.ToString(),
        });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal($"attach {_botId} {drop.Id} False", Assert.Single(_integrations.Calls));
        Assert.Contains(_botId, Assert.Single(_integrations.Integrations, i => i.Id == keep.Id).BotIds);
        Assert.DoesNotContain(_botId, Assert.Single(_integrations.Integrations, i => i.Id == drop.Id).BotIds);
    }

    [Fact]
    public async Task An_admin_in_a_space_without_integrations_sees_the_add_link_but_no_switches()
    {
        _api.Spaces = [new SpaceInfo(_api.Spaces[0].Id, "Home", "personal", "admin")];

        using var response = await Client().GetAsync($"/bots/{_botId}", TestContext.Current.CancellationToken);

        var body = await BodyAsync(response);
        Assert.Contains("href=\"/integrations\"", body, StringComparison.Ordinal);
        Assert.Contains("Add an integration", body, StringComparison.Ordinal);
        Assert.DoesNotContain("integrationIds", body, StringComparison.Ordinal);
        Assert.DoesNotContain("integrationsShown", body, StringComparison.Ordinal);
        Assert.DoesNotContain("MCP servers", body, StringComparison.Ordinal);
        Assert.DoesNotContain("<use href=\"#i-settings\"/></svg><span>Integrations</span>", body, StringComparison.Ordinal);
        Assert.Equal(1, _integrations.ListCalls);
    }

    [Fact]
    public async Task A_member_sees_no_block_and_the_integration_api_is_not_called()
    {
        _api.Spaces = [new SpaceInfo(_api.Spaces[0].Id, "Home", "personal", "member")];
        Add("Remote", "http", "https://example.com/mcp", _botId);

        using var response = await Client().GetAsync($"/bots/{_botId}", TestContext.Current.CancellationToken);

        var body = await BodyAsync(response);
        Assert.DoesNotContain("integrationIds", body, StringComparison.Ordinal);
        Assert.DoesNotContain("integrationsShown", body, StringComparison.Ordinal);
        Assert.DoesNotContain("MCP servers", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Add an integration", body, StringComparison.Ordinal);
        Assert.Equal(0, _integrations.ListCalls);
    }

    [Fact]
    public async Task An_api_error_shows_on_the_settings_page()
    {
        var on = Add("Remote", "http", "https://example.com/mcp", _botId);
        _integrations.AttachError = "This server runs on the computer of the bot. Turn on the computer of the bot first.";

        using var response = await PostFormAsync($"/bots/{_botId}", $"/bots/{_botId}", new()
        {
            ["name"] = "Helper",
            ["color"] = "blue",
            ["integrationsShown"] = "true",
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await BodyAsync(response);
        Assert.Contains("Turn on the computer of the bot first.", body, StringComparison.Ordinal);
        Assert.Contains($"name=\"integrationIds\" value=\"{on.Id}\" checked=\"checked\"", body, StringComparison.Ordinal);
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

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex TagPattern();
}
