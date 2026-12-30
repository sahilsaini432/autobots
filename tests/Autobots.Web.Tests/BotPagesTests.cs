using System.Net;
using System.Text.RegularExpressions;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Autobots.Web.Tests;

public sealed partial class BotPagesTests : IDisposable
{
    private readonly FakeApiClient _api = new()
    {
        Me = new AccountInfo(Guid.NewGuid(), "a@example.com", "Ada"),
        Spaces = [new SpaceInfo(Guid.NewGuid(), "Home", "personal", "owner")],
    };

    private readonly FakeBotApiClient _bots = new();
    private readonly FakeComputerApiClient _computers = new();
    private readonly FakeModels _models = new();
    private readonly WebApplicationFactory<Program> _factory;

    public BotPagesTests()
    {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.AddShellFakes();
                services.AddScoped<IApiClient>(_ => _api);
                services.AddScoped<IComputerApiClient>(_ => _computers);
                services.AddScoped<IBotApiClient>(_ => _bots);
                services.AddScoped<IModelApiClient>(_ => _models);
            }));
    }

    public void Dispose() => _factory.Dispose();

    private HttpClient Client() => _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

    private static async Task<string> BodyAsync(HttpResponseMessage response) =>
        await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

    [Fact]
    public async Task Home_shows_an_empty_state_with_a_way_to_create_a_bot()
    {
        using var response = await Client().GetAsync("/", TestContext.Current.CancellationToken);

        var body = await BodyAsync(response);
        Assert.Contains("Start with a bot", body, StringComparison.Ordinal);
        Assert.Contains("Create your first bot", body, StringComparison.Ordinal);
        Assert.Contains("href=\"/bots/new\"", body, StringComparison.Ordinal);
        Assert.Contains("Connect a model first", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Home_lists_bot_names_and_links_to_settings_without_showing_ids()
    {
        var bot = new BotInfo(Guid.NewGuid(), "Helper", "Answers questions", "", "blue");
        _bots.Bots.Add(bot);
        using var response = await Client().GetAsync("/", TestContext.Current.CancellationToken);

        var body = await BodyAsync(response);
        Assert.DoesNotContain("No bots yet.", body, StringComparison.Ordinal);
        Assert.Contains("Helper", body, StringComparison.Ordinal);
        Assert.Contains($"href=\"/bots/{bot.Id}\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain($">{bot.Id}<", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_create_page_offers_templates_and_a_template_fills_the_form()
    {
        var list = await BodyAsync(await Client().GetAsync("/bots/new", TestContext.Current.CancellationToken));
        Assert.Contains("href=\"/bots/new?template=coder\"", list, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"template\"", list, StringComparison.Ordinal);

        var filled = await BodyAsync(await Client().GetAsync("/bots/new?template=tester", TestContext.Current.CancellationToken));
        Assert.Contains("value=\"Tester\"", filled, StringComparison.Ordinal);
        Assert.Contains("You test the user&#x27;s software", filled, StringComparison.Ordinal);
        // The template picker belongs to the form that opens a template, not to the form that creates the bot.
        Assert.Contains("name=\"template\" value=\"tester\" form=\"template-form\"", filled, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Creating_a_bot_calls_the_api_and_returns_home()
    {
        using var response = await PostFormAsync("/bots/new", "/bots", new() { ["name"] = " Helper ", ["color"] = "teal", ["usesComputer"] = "true" });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/", response.Headers.Location?.OriginalString);
        var created = Assert.Single(_bots.Bots);
        Assert.Equal("teal", created.Color);
        Assert.True(created.UsesComputer);
        Assert.Equal($"create {_api.Spaces[0].Id} Helper", Assert.Single(_bots.Calls));
    }

    [Fact]
    public async Task Only_the_create_page_offers_the_computer_images()
    {
        _computers.Settings = new ComputerSettingsInfo("docker", [new("docker", "Docker")],
            [new("registry.test/computer:latest", "computer"), new("registry.test/computer-basic:latest", "computer-basic")]);
        var create = await BodyAsync(await Client().GetAsync("/bots/new", TestContext.Current.CancellationToken));
        Assert.Contains("name=\"computerImage\" value=\"registry.test/computer:latest\"", create, StringComparison.Ordinal);
        Assert.Contains("data-label=\"computer-basic\"", create, StringComparison.Ordinal);

        using var response = await PostFormAsync("/bots/new", "/bots", new() { ["name"] = "Helper", ["usesComputer"] = "true", ["computerImage"] = "registry.test/computer-basic:latest" });
        Assert.Equal("registry.test/computer-basic:latest", _bots.Created?.ComputerImage);

        var settings = await BodyAsync(await Client().GetAsync($"/bots/{_bots.Bots[0].Id}", TestContext.Current.CancellationToken));
        Assert.DoesNotContain("computerImage", settings, StringComparison.Ordinal);

        _computers.Settings = _computers.Settings with { Images = [new("registry.test/computer:latest", "computer")] };
        var single = await BodyAsync(await Client().GetAsync("/bots/new", TestContext.Current.CancellationToken));
        Assert.DoesNotContain("computerImage", single, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_create_shows_the_error_and_keeps_the_input()
    {
        _bots.CreateError = "A bot needs a name.";
        using var response = await PostFormAsync("/bots/new", "/bots", new() { ["name"] = "", ["description"] = "Keep me" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await BodyAsync(response);
        Assert.Contains("A bot needs a name.", body, StringComparison.Ordinal);
        Assert.Contains("Keep me", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_bot_menu_gets_the_computer_state_and_returns_to_its_page()
    {
        var bot = new BotInfo(Guid.NewGuid(), "Helper", "", "", "blue", UsesComputer: true, ComputerRunning: false);
        _bots.Bots.Add(bot);
        var home = await BodyAsync(await Client().GetAsync("/", TestContext.Current.CancellationToken));
        Assert.Matches($"data-bot-id=\"{bot.Id}\"[^>]*data-computer=\"stopped\"", home);

        using var started = await PostFormAsync("/bots/new", $"/bots/{bot.Id}/computer/start", new() { ["returnUrl"] = "/pages" });

        Assert.Equal(HttpStatusCode.Redirect, started.StatusCode);
        Assert.Equal("/pages", started.Headers.Location?.OriginalString);
    }

    [Theory]
    [InlineData("#aa33ff", "#aa33ff")]
    [InlineData("#aa33ff;x:y", "slate")]
    public async Task A_custom_color_is_kept_only_as_a_hex_value(string posted, string stored)
    {
        using var response = await PostFormAsync("/bots/new", "/bots", new() { ["name"] = "Helper", ["color"] = posted });

        Assert.Equal(stored, Assert.Single(_bots.Bots).Color);
    }

    [Fact]
    public async Task Settings_page_shows_the_saved_values_and_saving_updates_the_bot()
    {
        var bot = new BotInfo(Guid.NewGuid(), "Helper", "", "Be brief.", "blue");
        _bots.Bots.Add(bot);

        using var page = await Client().GetAsync($"/bots/{bot.Id}", TestContext.Current.CancellationToken);
        var body = await BodyAsync(page);
        Assert.Contains("Be brief.", body, StringComparison.Ordinal);
        Assert.Contains("value=\"Helper\"", body, StringComparison.Ordinal);

        using var saved = await PostFormAsync($"/bots/{bot.Id}", $"/bots/{bot.Id}", new() { ["name"] = "Renamed", ["color"] = "blue" });
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal("Renamed", Assert.Single(_bots.Bots).Name);
    }

    [Fact]
    public async Task Bot_settings_groups_details_and_management_into_one_accordion()
    {
        var bot = new BotInfo(Guid.NewGuid(), "Helper", "", "", "blue");
        _bots.Bots.Add(bot);

        using var page = await Client().GetAsync($"/bots/{bot.Id}", TestContext.Current.CancellationToken);
        var body = await BodyAsync(page);

        Assert.Contains("<details class=\"settings-card\" name=\"bot-settings\" open>", body, StringComparison.Ordinal);
        Assert.Contains("<details class=\"settings-card\" name=\"bot-settings\">", body, StringComparison.Ordinal);
        Assert.Contains("Bot details</span>", body, StringComparison.Ordinal);
        Assert.Contains("Manage bot</span>", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_model_row_stays_absent_when_the_person_has_no_connection_and_the_bot_has_none()
    {
        using var response = await Client().GetAsync("/bots/new", TestContext.Current.CancellationToken);

        var body = await BodyAsync(response);
        Assert.DoesNotContain("name=\"modelConnectionId\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Use the main model", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_model_row_shows_the_connection_name_and_the_main_model_choice()
    {
        var connection = new ModelConnectionInfo(Guid.NewGuid(), "My Claude", "anthropic-subscription", null, "m-one", true);
        _models.Connections = [connection];

        using var response = await Client().GetAsync("/bots/new", TestContext.Current.CancellationToken);

        var body = await BodyAsync(response);
        Assert.Contains("name=\"modelConnectionId\"", body, StringComparison.Ordinal);
        Assert.Contains("My Claude", body, StringComparison.Ordinal);
        Assert.Contains("Use the main model", body, StringComparison.Ordinal);
        Assert.Contains("data-defaults=", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_create_sends_the_chosen_connection_and_model()
    {
        var connection = new ModelConnectionInfo(Guid.NewGuid(), "My Claude", "anthropic-subscription", null, "m-one", true);
        _models.Connections = [connection];

        using var response = await PostFormAsync("/bots/new", "/bots", new()
        {
            ["name"] = "Helper",
            ["modelConnectionId"] = connection.Id.ToString(),
            ["modelId"] = "m-one",
        });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var created = Assert.Single(_bots.Bots);
        Assert.Equal(connection.Id, created.ModelConnectionId);
        Assert.Equal("m-one", created.ModelId);
    }

    [Fact]
    public async Task A_save_sends_the_chosen_connection_and_model()
    {
        var connection = new ModelConnectionInfo(Guid.NewGuid(), "My Claude", "anthropic-subscription", null, "m-one", true);
        _models.Connections = [connection];
        var bot = new BotInfo(Guid.NewGuid(), "Helper", "", "", "blue");
        _bots.Bots.Add(bot);

        using var response = await PostFormAsync($"/bots/{bot.Id}", $"/bots/{bot.Id}", new()
        {
            ["name"] = "Helper",
            ["modelConnectionId"] = connection.Id.ToString(),
            ["modelId"] = "m-one",
        });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var saved = Assert.Single(_bots.Bots);
        Assert.Equal(connection.Id, saved.ModelConnectionId);
        Assert.Equal("m-one", saved.ModelId);
    }

    [Fact]
    public async Task The_main_model_choice_clears_the_connection_and_the_model()
    {
        var connection = new ModelConnectionInfo(Guid.NewGuid(), "My Claude", "anthropic-subscription", null, "m-one", true);
        _models.Connections = [connection];
        var bot = new BotInfo(Guid.NewGuid(), "Helper", "", "", "blue", ModelConnectionId: connection.Id, ModelId: "m-one");
        _bots.Bots.Add(bot);

        using var response = await PostFormAsync($"/bots/{bot.Id}", $"/bots/{bot.Id}", new()
        {
            ["name"] = "Helper",
            ["modelConnectionId"] = "",
            ["modelId"] = "old-model",
        });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var saved = Assert.Single(_bots.Bots);
        Assert.Null(saved.ModelConnectionId);
        Assert.Null(saved.ModelId);
    }

    [Fact]
    public async Task A_failed_create_keeps_the_chosen_connection_and_model()
    {
        var connection = new ModelConnectionInfo(Guid.NewGuid(), "My Claude", "anthropic-subscription", null, "m-one", true);
        _models.Connections = [connection];
        _bots.CreateError = "A bot needs a name.";

        using var response = await PostFormAsync("/bots/new", "/bots", new()
        {
            ["name"] = "",
            ["modelConnectionId"] = connection.Id.ToString(),
            ["modelId"] = "m-one",
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await BodyAsync(response);
        Assert.Contains("A bot needs a name.", body, StringComparison.Ordinal);
        Assert.Contains($"name=\"modelConnectionId\" value=\"{connection.Id}\"", body, StringComparison.Ordinal);
        Assert.Contains("My Claude", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_bot_with_an_unknown_connection_shows_it_as_another_member_and_never_shows_the_id()
    {
        var other = Guid.NewGuid();
        var bot = new BotInfo(Guid.NewGuid(), "Helper", "", "", "blue", ModelConnectionId: other, ModelId: "m-one");
        _bots.Bots.Add(bot);

        using var response = await Client().GetAsync($"/bots/{bot.Id}", TestContext.Current.CancellationToken);

        var body = await BodyAsync(response);
        Assert.Contains("Connection of another member", body, StringComparison.Ordinal);
        Assert.Contains($"name=\"modelConnectionId\" value=\"{other}\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain($">{other}<", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_settings_page_lists_the_tools_that_are_on_and_saving_changes_ask_first()
    {
        var bot = new BotInfo(Guid.NewGuid(), "Helper", "", "", "blue");
        _bots.Bots.Add(bot);

        using var page = await Client().GetAsync($"/bots/{bot.Id}", TestContext.Current.CancellationToken);
        var body = await BodyAsync(page);
        Assert.Contains("value=\"web_fetch\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("value=\"web_search\"", body, StringComparison.Ordinal);

        using var saved = await PostFormAsync($"/bots/{bot.Id}", $"/bots/{bot.Id}", new() { ["name"] = "Helper", ["color"] = "blue", ["toolsShown"] = "true", ["askFirst"] = "web_fetch" });
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.True(_bots.Tools.Single(t => t.Name == "web_fetch").AskFirst);
    }

    [Fact]
    public async Task Each_settings_card_saves_only_its_own_changes()
    {
        var bot = new BotInfo(Guid.NewGuid(), "Helper", "Original", "", "blue");
        _bots.Bots.Add(bot);
        _bots.Tools[1] = _bots.Tools[1] with { AskFirst = true };

        using var page = await Client().GetAsync($"/bots/{bot.Id}", TestContext.Current.CancellationToken);
        var body = await BodyAsync(page);
        Assert.Matches("name=\"section\" value=\"details\"[\\s\\S]*?class=\"settings-card-actions\"><button type=\"submit\" class=\"button primary\">Save</button>", body);
        Assert.Matches("name=\"section\" value=\"tools\"[\\s\\S]*?class=\"settings-card-actions\"><button type=\"submit\" class=\"button primary\">Save</button>", body);

        using var tools = await PostFormAsync($"/bots/{bot.Id}", $"/bots/{bot.Id}", new()
        {
            ["section"] = "tools",
            ["name"] = "Should not save",
            ["toolsShown"] = "true",
            ["askFirst"] = "web_fetch",
        });
        Assert.Equal(HttpStatusCode.Redirect, tools.StatusCode);
        Assert.Equal(bot, Assert.Single(_bots.Bots));
        Assert.All(_bots.Tools, t => Assert.True(t.AskFirst));

        using var details = await PostFormAsync($"/bots/{bot.Id}", $"/bots/{bot.Id}", new()
        {
            ["section"] = "details",
            ["name"] = "Updated",
            ["color"] = "blue",
            ["toolsShown"] = "true",
        });
        Assert.Equal(HttpStatusCode.Redirect, details.StatusCode);
        Assert.Equal("Updated", Assert.Single(_bots.Bots).Name);
        Assert.All(_bots.Tools, t => Assert.True(t.AskFirst));
    }

    [Fact]
    public async Task The_install_tools_ask_first_by_default_and_a_save_without_a_change_sends_no_request()
    {
        var bot = new BotInfo(Guid.NewGuid(), "Helper", "", "", "blue");
        _bots.Bots.Add(bot);
        _bots.Tools.Clear();
        _bots.Tools.Add(new("install_skill", "Install a skill.", true, true));
        _bots.Tools.Add(new("install_mcp_server", "Install an MCP server.", true, true));

        using var page = await Client().GetAsync($"/bots/{bot.Id}", TestContext.Current.CancellationToken);
        var body = await BodyAsync(page);
        Assert.True(Regex.IsMatch(body, "id=\"ask-install_skill\"[^>]*checked", RegexOptions.Singleline));
        Assert.True(Regex.IsMatch(body, "id=\"ask-install_mcp_server\"[^>]*checked", RegexOptions.Singleline));

        using var saved = await PostFormValuesAsync($"/bots/{bot.Id}", $"/bots/{bot.Id}", new[]
        {
            new KeyValuePair<string, string>("name", "Helper"),
            new KeyValuePair<string, string>("color", "blue"),
            new KeyValuePair<string, string>("toolsShown", "true"),
            new KeyValuePair<string, string>("askFirst", "install_skill"),
            new KeyValuePair<string, string>("askFirst", "install_mcp_server"),
        });
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.DoesNotContain(_bots.Calls, c => c.StartsWith("ask-first", StringComparison.Ordinal));
        Assert.All(_bots.Tools, t => Assert.True(t.AskFirst));

        using var turnedOff = await PostFormValuesAsync($"/bots/{bot.Id}", $"/bots/{bot.Id}", new[]
        {
            new KeyValuePair<string, string>("name", "Helper"),
            new KeyValuePair<string, string>("color", "blue"),
            new KeyValuePair<string, string>("toolsShown", "true"),
        });
        Assert.Equal(HttpStatusCode.Redirect, turnedOff.StatusCode);
        Assert.Contains("ask-first install_skill False", _bots.Calls);
        Assert.Contains("ask-first install_mcp_server False", _bots.Calls);
        Assert.All(_bots.Tools, t => Assert.False(t.AskFirst));
    }

    [Fact]
    public async Task Deleting_removes_the_bot_and_an_unknown_bot_is_not_found()
    {
        var bot = new BotInfo(Guid.NewGuid(), "Helper", "", "", "");
        _bots.Bots.Add(bot);

        using var deleted = await PostFormAsync($"/bots/{bot.Id}", $"/bots/{bot.Id}/delete", []);
        Assert.Equal(HttpStatusCode.Redirect, deleted.StatusCode);
        Assert.Empty(_bots.Bots);

        using var missing = await Client().GetAsync($"/bots/{Guid.NewGuid()}", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Bot_settings_list_secret_names_and_never_their_values()
    {
        _computers.Settings = new ComputerSettingsInfo("docker", [new("docker", "Docker")]);
        var bot = new BotInfo(Guid.NewGuid(), "Helper", "", "", "blue", UsesComputer: true);
        _bots.Bots.Add(bot);
        _bots.Secrets.Add(new SecretInfo("GITHUB_TOKEN", DateTimeOffset.UnixEpoch));

        using var response = await Client().GetAsync($"/bots/{bot.Id}", TestContext.Current.CancellationToken);

        var body = await BodyAsync(response);
        Assert.Contains("GITHUB_TOKEN", body, StringComparison.Ordinal);
        Assert.Contains("Add secret", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Adding_a_secret_sends_it_to_the_api_and_returns_to_the_settings()
    {
        var bot = new BotInfo(Guid.NewGuid(), "Helper", "", "", "blue");
        _bots.Bots.Add(bot);

        using var response = await PostFormAsync($"/bots/{bot.Id}", $"/bots/{bot.Id}/secrets", new() { ["name"] = "GITHUB_TOKEN", ["value"] = "ghp_example_value" });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal($"/bots/{bot.Id}", response.Headers.Location?.OriginalString);
        Assert.Contains(("GITHUB_TOKEN", "ghp_example_value"), _bots.SetSecrets);
    }

    [Fact]
    public async Task Bot_pages_send_a_signed_out_visitor_to_sign_in()
    {
        _api.Me = null;
        using var response = await Client().GetAsync("/bots/new", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/sign-in", response.Headers.Location?.OriginalString);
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

    private async Task<HttpResponseMessage> PostFormValuesAsync(string tokenPage, string path, IEnumerable<KeyValuePair<string, string>> fields)
    {
        var client = Client();
        using var page = await client.GetAsync(tokenPage, TestContext.Current.CancellationToken);
        var body = await BodyAsync(page);
        var token = new KeyValuePair<string, string>("__RequestVerificationToken", TokenPattern().Match(body).Groups[1].Value);
        var cookie = page.Headers.GetValues("Set-Cookie").First(c => c.Contains(".AspNetCore.Antiforgery", StringComparison.Ordinal)).Split(';')[0];
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(fields.Append(token)) };
        request.Headers.Add("Cookie", cookie);
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();
}
