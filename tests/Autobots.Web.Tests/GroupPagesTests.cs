using System.Net;
using System.Text.RegularExpressions;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Autobots.Web.Tests;

public sealed partial class GroupPagesTests : IDisposable
{
    private readonly Guid _spaceId = Guid.NewGuid();

    private readonly FakeApiClient _api;

    private readonly FakeBotApiClient _bots = new();
    private readonly FakeGroupApiClient _groups = new();
    private readonly FakeChatApiClient _chats = new();
    private readonly WebApplicationFactory<Program> _factory;

    public GroupPagesTests()
    {
        _api = new FakeApiClient
        {
            Me = new AccountInfo(Guid.NewGuid(), "a@example.com", "Ada"),
            Spaces = [new SpaceInfo(_spaceId, "Home", "personal", "owner")],
        };
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.AddShellFakes();
                services.AddScoped<IApiClient>(_ => _api);
                services.AddScoped<IBotApiClient>(_ => _bots);
                services.AddScoped<IGroupApiClient>(_ => _groups);
                services.AddScoped<IChatApiClient>(_ => _chats);
            }));
    }

    public void Dispose() => _factory.Dispose();

    private HttpClient Client() => _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

    private static async Task<string> BodyAsync(HttpResponseMessage response) =>
        await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

    private BotInfo AddBot(string name, string color) => AddBot(name, color, "");

    private BotInfo AddBot(string name, string color, string description)
    {
        var bot = new BotInfo(Guid.NewGuid(), name, description, "", color);
        _bots.Bots.Add(bot);
        return bot;
    }

    [Fact]
    public async Task Creating_a_group_opens_a_new_group_chat()
    {
        var helper = AddBot("Helper", "blue", "Answers questions");
        var coder = AddBot("Coder", "green");

        using var response = await PostFormValuesAsync("/groups/new", "/groups", new[]
        {
            new KeyValuePair<string, string>("name", "Crew"),
            new KeyValuePair<string, string>("botIds", helper.Id.ToString()),
            new KeyValuePair<string, string>("botIds", coder.Id.ToString()),
            new KeyValuePair<string, string>("leadBotId", helper.Id.ToString()),
        });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal($"/chats/{_chats.ThreadId}", response.Headers.Location?.OriginalString);
        var group = Assert.Single(_groups.Groups);
        Assert.Equal("Crew", group.Name);
        Assert.Equal(helper.Id, group.LeadBotId);
        Assert.Equal([helper.Id, coder.Id], group.BotIds);
        Assert.Contains($"create group {group.Id}", _chats.Calls);
    }

    [Fact]
    public async Task A_lead_that_is_not_switched_on_is_added_to_the_bots()
    {
        var helper = AddBot("Helper", "blue");
        var coder = AddBot("Coder", "green");

        using var response = await PostFormValuesAsync("/groups/new", "/groups", new[]
        {
            new KeyValuePair<string, string>("name", "Crew"),
            new KeyValuePair<string, string>("botIds", helper.Id.ToString()),
            new KeyValuePair<string, string>("leadBotId", coder.Id.ToString()),
        });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var group = Assert.Single(_groups.Groups);
        Assert.Equal(coder.Id, group.LeadBotId);
        Assert.Equal([helper.Id, coder.Id], group.BotIds);
    }

    [Fact]
    public async Task A_failed_create_keeps_the_input_and_the_error()
    {
        var helper = AddBot("Helper", "blue");
        var coder = AddBot("Coder", "green");
        _groups.CreateError = "A group with this name exists.";

        using var response = await PostFormValuesAsync("/groups/new", "/groups", new[]
        {
            new KeyValuePair<string, string>("name", "Crew"),
            new KeyValuePair<string, string>("botIds", helper.Id.ToString()),
            new KeyValuePair<string, string>("botIds", coder.Id.ToString()),
            new KeyValuePair<string, string>("leadBotId", coder.Id.ToString()),
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await BodyAsync(response);
        Assert.Contains("A group with this name exists.", body, StringComparison.Ordinal);
        Assert.Contains("value=\"Crew\"", body, StringComparison.Ordinal);
        Assert.Contains($"name=\"leadBotId\" value=\"{coder.Id}\"", body, StringComparison.Ordinal);
        Assert.Empty(_groups.Groups);
    }

    [Fact]
    public async Task Saving_a_group_returns_to_its_settings()
    {
        var helper = AddBot("Helper", "blue");
        var coder = AddBot("Coder", "green");
        var group = new GroupInfo(Guid.NewGuid(), "Crew", helper.Id, [helper.Id, coder.Id]);
        _groups.Groups.Add(group);

        var page = await BodyAsync(await Client().GetAsync($"/groups/{group.Id}", TestContext.Current.CancellationToken));
        Assert.Contains("value=\"Crew\"", page, StringComparison.Ordinal);
        Assert.Contains($"name=\"leadBotId\" value=\"{helper.Id}\"", page, StringComparison.Ordinal);
        Assert.Contains("Answers a message that tags no bot.", page, StringComparison.Ordinal);

        using var saved = await PostFormValuesAsync($"/groups/{group.Id}", $"/groups/{group.Id}", new[]
        {
            new KeyValuePair<string, string>("name", "Renamed"),
            new KeyValuePair<string, string>("botIds", helper.Id.ToString()),
            new KeyValuePair<string, string>("botIds", coder.Id.ToString()),
            new KeyValuePair<string, string>("leadBotId", coder.Id.ToString()),
        });

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal($"/groups/{group.Id}", saved.Headers.Location?.OriginalString);
        var updated = Assert.Single(_groups.Groups);
        Assert.Equal("Renamed", updated.Name);
        Assert.Equal(coder.Id, updated.LeadBotId);
    }

    [Fact]
    public async Task Delete_needs_an_admin()
    {
        var helper = AddBot("Helper", "blue");
        var coder = AddBot("Coder", "green");
        var group = new GroupInfo(Guid.NewGuid(), "Crew", helper.Id, [helper.Id, coder.Id]);
        _groups.Groups.Add(group);

        _api.Spaces = [new SpaceInfo(_spaceId, "Home", "personal", "member")];
        var page = await BodyAsync(await Client().GetAsync($"/groups/{group.Id}", TestContext.Current.CancellationToken));
        Assert.DoesNotContain("Delete group", page, StringComparison.Ordinal);
        Assert.DoesNotContain($"/groups/{group.Id}/delete", page, StringComparison.Ordinal);

        using var refused = await PostFormAsync($"/groups/{group.Id}", $"/groups/{group.Id}/delete", []);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Single(_groups.Groups);

        _api.Spaces = [new SpaceInfo(_spaceId, "Home", "personal", "owner")];
        using var deleted = await PostFormAsync($"/groups/{group.Id}", $"/groups/{group.Id}/delete", []);
        Assert.Equal(HttpStatusCode.Redirect, deleted.StatusCode);
        Assert.Empty(_groups.Groups);
    }

    [Fact]
    public async Task Fewer_than_two_bots_show_the_empty_state()
    {
        AddBot("Helper", "blue");

        using var response = await Client().GetAsync("/groups/new", TestContext.Current.CancellationToken);

        var body = await BodyAsync(response);
        Assert.Contains("A group needs at least two bots.", body, StringComparison.Ordinal);
        Assert.Contains("Create bot", body, StringComparison.Ordinal);
        Assert.Contains("href=\"/bots/new\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"botIds\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_existing_group_shows_its_form_and_delete_button_with_one_bot()
    {
        var helper = AddBot("Helper", "blue");
        var group = new GroupInfo(Guid.NewGuid(), "Crew", helper.Id, [helper.Id]);
        _groups.Groups.Add(group);

        var body = await BodyAsync(await Client().GetAsync($"/groups/{group.Id}", TestContext.Current.CancellationToken));

        Assert.DoesNotContain("A group needs at least two bots.", body, StringComparison.Ordinal);
        Assert.Contains("value=\"Crew\"", body, StringComparison.Ordinal);
        Assert.Contains("name=\"botIds\"", body, StringComparison.Ordinal);
        Assert.Contains("Delete group", body, StringComparison.Ordinal);
        Assert.Contains($"/groups/{group.Id}/delete", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_sidebar_shows_a_group_with_its_chats_and_other_chats_does_not_repeat_it()
    {
        var helper = AddBot("Helper", "blue");
        var coder = AddBot("Coder", "green");
        var group = new GroupInfo(Guid.NewGuid(), "Crew", helper.Id, [helper.Id, coder.Id]);
        _groups.Groups.Add(group);
        _chats.BotId = null;
        _chats.GroupId = group.Id;

        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Add("Cookie", $"sidebar-open={group.Id}");

        var page = await BodyAsync(await Client().SendAsync(request, TestContext.Current.CancellationToken));

        Assert.Matches($"data-group-id=\"{group.Id}\"[^>]*>\\s*<details class=\"bot-tree\" open=", page);
        Assert.Contains("Groups", page, StringComparison.Ordinal);
        Assert.Contains("Crew", page, StringComparison.Ordinal);
        Assert.Contains("Last words", page, StringComparison.Ordinal);
        Assert.Contains($"name=\"groupId\" value=\"{group.Id}\"", page, StringComparison.Ordinal);
        Assert.Contains($"href=\"/groups/{group.Id}\"", page, StringComparison.Ordinal);
        Assert.Contains("Group settings", page, StringComparison.Ordinal);
        Assert.Contains("Create group", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Other chats", page, StringComparison.Ordinal);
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
