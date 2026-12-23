using System.Net;
using System.Text.RegularExpressions;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Autobots.Web.Tests;

public sealed partial class ChatPagesTests : IDisposable
{
    private readonly FakeApiClient _api = new()
    {
        Me = new AccountInfo(Guid.NewGuid(), "a@example.com", "Ada"),
        Spaces = [new SpaceInfo(Guid.NewGuid(), "Home", "personal", "owner")],
    };

    private readonly FakeBotApiClient _bots = new();
    private readonly FakeGroupApiClient _groups = new();
    private readonly FakeChatApiClient _chats = new();
    private readonly WebApplicationFactory<Program> _factory;

    public ChatPagesTests()
    {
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

    private static MessageInfo Message(string role, params BlockInfo[] blocks) => new(Guid.NewGuid(), 0, role, blocks, DateTimeOffset.UtcNow);

    private static MessageInfo Message(string role, Guid? botId, params BlockInfo[] blocks) => new(Guid.NewGuid(), 0, role, blocks, DateTimeOffset.UtcNow, botId);

    private static BlockInfo Text(string text) => new("text", text, null, "", 0);

    [Fact]
    public async Task The_sidebar_opens_the_bot_of_the_chat_and_the_bots_that_the_person_opened()
    {
        var helper = new BotInfo(Guid.NewGuid(), "Helper", "", "", "blue");
        var coder = new BotInfo(Guid.NewGuid(), "Coder", "", "", "green");
        var tester = new BotInfo(Guid.NewGuid(), "Tester", "", "", "violet", UsesComputer: true, ComputerRunning: false);
        _bots.Bots.AddRange([helper, coder, tester]);
        _chats.BotId = helper.Id;
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/chats/{_chats.ThreadId}");
        request.Headers.Add("Cookie", $"sidebar-open={coder.Id}.not-an-id");

        var page = await BodyAsync(await Client().SendAsync(request, TestContext.Current.CancellationToken));

        static bool Open(string page, Guid bot) => Regex.IsMatch(page, $"data-bot-id=\"{bot}\"[^>]*>\\s*<details class=\"bot-tree\" open=");
        Assert.True(Open(page, helper.Id));
        Assert.True(Open(page, coder.Id));
        Assert.False(Open(page, tester.Id));
        Assert.Contains($"name=\"botId\" value=\"{tester.Id}\"", page, StringComparison.Ordinal);
        Assert.Contains("data-bot-settings", page, StringComparison.Ordinal);
        Assert.Contains("class=\"chat-workspace c-blue\"", page, StringComparison.Ordinal);

        // A bot whose computer is stopped shows as offline. A bot without a computer is always online.
        static bool Online(string page, Guid bot) => Regex.IsMatch(page, $"data-bot-id=\"{bot}\"[^>]*>(?:(?!bot-entry).)*?data-online=\"true\"", RegexOptions.Singleline);
        Assert.True(Online(page, helper.Id));
        Assert.False(Online(page, tester.Id));
    }

    [Fact]
    public async Task The_chat_menu_renames_deletes_and_exports_a_chat()
    {
        _chats.Messages.Add(Message("user", Text("Hello **there**")));
        _chats.Messages.Add(Message("bot", Text("Hi.")));
        var thread = await BodyAsync(await Client().GetAsync($"/chats/{_chats.ThreadId}", TestContext.Current.CancellationToken));
        Assert.Contains($"data-chat-id=\"{_chats.ThreadId}\"", thread, StringComparison.Ordinal);
        Assert.Contains("id=\"chat-menu\"", thread, StringComparison.Ordinal);
        Assert.Contains("data-chat-new", thread, StringComparison.Ordinal);
        var botId = Guid.NewGuid();
        _bots.Bots.Add(new BotInfo(botId, "Helper", "", "", "blue"));
        _chats.BotId = botId;
        Assert.Contains($"data-bot-id=\"{botId}\"", await BodyAsync(await Client().GetAsync($"/chats/{_chats.ThreadId}", TestContext.Current.CancellationToken)), StringComparison.Ordinal);
        using var started = await PostFormAsync($"/chats/{_chats.ThreadId}", "/chats", new() { ["botId"] = botId.ToString() });
        Assert.Equal(HttpStatusCode.Redirect, started.StatusCode);
        Assert.Contains($"create {botId}", _chats.Calls);

        using var renamed = await PostFormAsync($"/chats/{_chats.ThreadId}", $"/chats/{_chats.ThreadId}/rename", new() { ["title"] = "Trip plan", ["returnUrl"] = $"/chats/{_chats.ThreadId}" });
        Assert.Equal(HttpStatusCode.Redirect, renamed.StatusCode);
        Assert.Equal($"/chats/{_chats.ThreadId}", renamed.Headers.Location?.OriginalString);
        Assert.Contains("rename [Trip plan]", _chats.Calls);
        Assert.Contains("<h1>Trip plan</h1>", await BodyAsync(await Client().GetAsync($"/chats/{_chats.ThreadId}", TestContext.Current.CancellationToken)), StringComparison.Ordinal);

        using var export = await Client().GetAsync($"/chats/{_chats.ThreadId}/export", TestContext.Current.CancellationToken);
        Assert.Equal("Trip-plan.md", export.Content.Headers.ContentDisposition?.FileName ?? export.Content.Headers.ContentDisposition?.FileNameStar);
        var markdown = await BodyAsync(export);
        Assert.StartsWith("# Trip plan", markdown, StringComparison.Ordinal);
        Assert.Contains("## You", markdown, StringComparison.Ordinal);
        Assert.Contains("Hello **there**", markdown, StringComparison.Ordinal);

        // A return address that leaves the site, or points to the deleted chat, goes to the chat list.
        using var elsewhere = await PostFormAsync($"/chats/{_chats.ThreadId}", $"/chats/{_chats.ThreadId}/delete", new() { ["returnUrl"] = $"/chats/{_chats.ThreadId}" });
        Assert.Equal("/chats", elsewhere.Headers.Location?.OriginalString);
        using var outside = await PostFormAsync($"/chats/{_chats.ThreadId}", $"/chats/{_chats.ThreadId}/rename", new() { ["title"] = "", ["returnUrl"] = "https://example.com/" });
        Assert.Equal("/chats", outside.Headers.Location?.OriginalString);
        Assert.Contains("delete", _chats.Calls);
    }

    [Fact]
    public async Task The_thread_page_renders_markdown_and_escapes_html_and_bad_links()
    {
        _chats.Messages.Add(Message("user", Text("Hello **bold** <script>alert(1)</script> [x](javascript:alert(1))")));
        using var response = await Client().GetAsync($"/chats/{_chats.ThreadId}", TestContext.Current.CancellationToken);

        var body = await BodyAsync(response);
        Assert.Contains("<strong>bold</strong>", body, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>alert", body, StringComparison.Ordinal);
        Assert.DoesNotContain("javascript:", body, StringComparison.Ordinal);
        Assert.Contains($"data-live-topic=\"thread:{_chats.ThreadId:D}\"", body, StringComparison.Ordinal);
        Assert.Contains("/js/signalr.min.js", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_thread_page_offers_the_terminal_and_the_screen_and_the_embedded_page_does_not()
    {
        var botId = Guid.NewGuid();
        _chats.BotId = botId;
        var page = await BodyAsync(await Client().GetAsync($"/chats/{_chats.ThreadId}", TestContext.Current.CancellationToken));
        Assert.Contains($"hx-get=\"/bots/{botId}/screen/panel\"", page, StringComparison.Ordinal);
        Assert.Contains("data-tool-toggle=\"terminal\"", page, StringComparison.Ordinal);
        Assert.Contains("data-tool-toggle=\"screen\"", page, StringComparison.Ordinal);
        Assert.Contains($"data-terminal-url=\"/bots/{botId}/screen/terminal\"", page, StringComparison.Ordinal);

        var embedded = await BodyAsync(await Client().GetAsync($"/chats/{_chats.ThreadId}?embed=true", TestContext.Current.CancellationToken));
        Assert.DoesNotContain("screen/panel", embedded, StringComparison.Ordinal);
        Assert.DoesNotContain("data-tool-toggle", embedded, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_messages_fragment_shows_an_attachment_as_a_download_link_without_ids_as_text()
    {
        var fileId = Guid.NewGuid();
        _chats.Messages.Add(Message("user", new BlockInfo("attachment", "", fileId, "notes.txt", 2048)));
        using var response = await Client().GetAsync($"/chats/{_chats.ThreadId}/messages", TestContext.Current.CancellationToken);

        var body = await BodyAsync(response);
        Assert.Contains($"href=\"/chats/{_chats.ThreadId}/files/{fileId}\"", body, StringComparison.Ordinal);
        Assert.Contains("notes.txt", body, StringComparison.Ordinal);
        Assert.Contains("2 KB", body, StringComparison.Ordinal);
        Assert.DoesNotContain("<html", body, StringComparison.Ordinal);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task A_tool_call_that_waits_shows_an_approval_card_and_a_decision_reaches_the_api()
    {
        var approval = Guid.NewGuid();
        var call = new BlockInfo("tool_call", "", null, "", 0, "web_fetch", "awaiting", "https://example.test/page", "", approval);
        _chats.Messages.Add(Message("bot", call));
        _chats.Run = new RunInfo("waiting", null);

        using var fragment = await Client().GetAsync($"/chats/{_chats.ThreadId}/messages", TestContext.Current.CancellationToken);
        var body = await BodyAsync(fragment);
        Assert.Contains("web_fetch", body, StringComparison.Ordinal);
        Assert.Contains("The bot asks to use this tool.", body, StringComparison.Ordinal);
        Assert.Contains("https://example.test/page", body, StringComparison.Ordinal);
        Assert.Contains($"data-decide=\"/chats/{_chats.ThreadId}/approvals/{approval}/approve\"", body, StringComparison.Ordinal);
        Assert.Contains($"data-decide=\"/chats/{_chats.ThreadId}/approvals/{approval}/deny\"", body, StringComparison.Ordinal);

        using var denied = await PostFormAsync($"/chats/{_chats.ThreadId}", $"/chats/{_chats.ThreadId}/approvals/{approval}/deny", []);
        Assert.Equal(HttpStatusCode.NoContent, denied.StatusCode);
        Assert.Contains($"deny {approval}", _chats.Calls);

        // After the run ends, the same call shows no buttons.
        _chats.Run = RunInfo.Idle;
        using var after = await Client().GetAsync($"/chats/{_chats.ThreadId}/messages", TestContext.Current.CancellationToken);
        Assert.DoesNotContain("data-decide", await BodyAsync(after), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_install_skill_call_that_waits_shows_the_full_source_and_no_cut_text()
    {
        var approval = Guid.NewGuid();
        var call = new BlockInfo("tool_call", "", null, "", 0, "install_skill", "awaiting", "cut-text", "", approval, """{"github":"acme/kit"}""");
        _chats.Messages.Add(Message("bot", call));
        _chats.Run = new RunInfo("waiting", null);

        using var fragment = await Client().GetAsync($"/chats/{_chats.ThreadId}/messages", TestContext.Current.CancellationToken);
        var body = await BodyAsync(fragment);
        Assert.Contains("The bot asks to install a skill.", body, StringComparison.Ordinal);
        Assert.Contains("GitHub: acme/kit", body, StringComparison.Ordinal);
        Assert.DoesNotContain("The bot asks to use this tool.", body, StringComparison.Ordinal);
        Assert.DoesNotContain("cut-text", body, StringComparison.Ordinal);
        Assert.Contains($"data-decide=\"/chats/{_chats.ThreadId}/approvals/{approval}/approve\"", body, StringComparison.Ordinal);
        Assert.Contains($"data-decide=\"/chats/{_chats.ThreadId}/approvals/{approval}/deny\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_install_mcp_server_call_that_waits_shows_the_name_the_address_and_the_secret_names()
    {
        var approval = Guid.NewGuid();
        var call = new BlockInfo("tool_call", "", null, "", 0, "install_mcp_server", "awaiting", "cut-text", "", approval,
            """{"name":"Demo Server","url":"https://example.test/mcp","headers":{"Authorization":"Bearer DEMO_TOKEN"}}""");
        _chats.Messages.Add(Message("bot", call));
        _chats.Run = new RunInfo("waiting", null);

        using var fragment = await Client().GetAsync($"/chats/{_chats.ThreadId}/messages", TestContext.Current.CancellationToken);
        var body = await BodyAsync(fragment);
        Assert.Contains("The bot asks to add an MCP server.", body, StringComparison.Ordinal);
        Assert.Contains("Name: Demo Server", body, StringComparison.Ordinal);
        Assert.Contains("Address: https://example.test/mcp", body, StringComparison.Ordinal);
        Assert.Contains("Header Authorization: Bearer DEMO_TOKEN", body, StringComparison.Ordinal);
        Assert.DoesNotContain("The bot asks to use this tool.", body, StringComparison.Ordinal);
        Assert.DoesNotContain("cut-text", body, StringComparison.Ordinal);
        Assert.Contains($"data-decide=\"/chats/{_chats.ThreadId}/approvals/{approval}/approve\"", body, StringComparison.Ordinal);
        Assert.Contains($"data-decide=\"/chats/{_chats.ThreadId}/approvals/{approval}/deny\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_long_command_of_an_install_call_shows_in_full_and_quotes_an_argument_with_a_space()
    {
        var approval = Guid.NewGuid();
        var longToken = new string('x', 200);
        var arguments = $"{{\"name\":\"Local Helper\",\"command\":\"python3\",\"args\":[\"-m\",\"helper module\",\"{longToken}\"],\"env\":{{\"API_KEY\":\"HELPER_KEY\"}}}}";
        var call = new BlockInfo("tool_call", "", null, "", 0, "install_mcp_server", "awaiting", "cut-text", "", approval, arguments);
        _chats.Messages.Add(Message("bot", call));
        _chats.Run = new RunInfo("waiting", null);

        using var fragment = await Client().GetAsync($"/chats/{_chats.ThreadId}/messages", TestContext.Current.CancellationToken);
        var body = await BodyAsync(fragment);
        Assert.Contains("Name: Local Helper", body, StringComparison.Ordinal);
        Assert.Contains("Command: python3 -m &quot;helper module&quot;", body, StringComparison.Ordinal);
        Assert.Contains(longToken, body, StringComparison.Ordinal);
        Assert.Contains("Variable API_KEY: secret HELPER_KEY", body, StringComparison.Ordinal);
        Assert.DoesNotContain("cut-text", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_install_call_with_html_in_an_argument_shows_the_argument_escaped()
    {
        var approval = Guid.NewGuid();
        var call = new BlockInfo("tool_call", "", null, "", 0, "install_skill", "awaiting", "cut-text", "", approval, """{"github":"<script>alert(1)</script>"}""");
        _chats.Messages.Add(Message("bot", call));
        _chats.Run = new RunInfo("waiting", null);

        using var fragment = await Client().GetAsync($"/chats/{_chats.ThreadId}/messages", TestContext.Current.CancellationToken);
        var body = await BodyAsync(fragment);
        Assert.Contains("The bot asks to install a skill.", body, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>alert(1)</script>", body, StringComparison.Ordinal);
        Assert.Contains("GitHub: &lt;script&gt;alert(1)&lt;/script&gt;", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_install_call_without_a_source_shows_the_raw_arguments()
    {
        var approval = Guid.NewGuid();
        var call = new BlockInfo("tool_call", "", null, "", 0, "install_mcp_server", "awaiting", "cut-text", "", approval, "{}");
        _chats.Messages.Add(Message("bot", call));
        _chats.Run = new RunInfo("waiting", null);

        using var fragment = await Client().GetAsync($"/chats/{_chats.ThreadId}/messages", TestContext.Current.CancellationToken);
        var body = await BodyAsync(fragment);
        Assert.Contains("The bot asks to add an MCP server.", body, StringComparison.Ordinal);
        Assert.Contains("{}", body, StringComparison.Ordinal);
        Assert.Contains($"data-decide=\"/chats/{_chats.ThreadId}/approvals/{approval}/approve\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_install_mcp_server_call_with_a_catalog_id_shows_the_arguments()
    {
        var approval = Guid.NewGuid();
        var call = new BlockInfo("tool_call", "", null, "", 0, "install_mcp_server", "awaiting", "cut-text", "", approval,
            """{"name":"Catalog Demo","catalog_id":"acme/demo","args":["--flag","two words"],"headers":{"Authorization":"Bearer DEMO_TOKEN"}}""");
        _chats.Messages.Add(Message("bot", call));
        _chats.Run = new RunInfo("waiting", null);

        using var fragment = await Client().GetAsync($"/chats/{_chats.ThreadId}/messages", TestContext.Current.CancellationToken);
        var body = await BodyAsync(fragment);
        Assert.Contains("Name: Catalog Demo", body, StringComparison.Ordinal);
        Assert.Contains("Catalog: acme/demo --flag &quot;two words&quot;", body, StringComparison.Ordinal);
        Assert.Contains("Header Authorization: Bearer DEMO_TOKEN", body, StringComparison.Ordinal);
        Assert.DoesNotContain("cut-text", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_install_mcp_server_call_with_args_beside_a_url_shows_the_raw_arguments()
    {
        var approval = Guid.NewGuid();
        var call = new BlockInfo("tool_call", "", null, "", 0, "install_mcp_server", "awaiting", "cut-text", "", approval,
            """{"name":"Demo","url":"https://example.test/mcp","args":["hidden"]}""");
        _chats.Messages.Add(Message("bot", call));
        _chats.Run = new RunInfo("waiting", null);

        using var fragment = await Client().GetAsync($"/chats/{_chats.ThreadId}/messages", TestContext.Current.CancellationToken);
        var body = await BodyAsync(fragment);
        Assert.Contains("The bot asks to add an MCP server.", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Address: ", body, StringComparison.Ordinal);
        Assert.Contains("&quot;hidden&quot;", body, StringComparison.Ordinal);
    }

    [Fact]
    public void ApprovalCard_shows_a_label_for_each_source()
    {
        Assert.Equal(["Library: acme/kit"], ApprovalCard.Lines("install_skill", """{"library_name":"acme/kit"}"""));
        Assert.Equal(["GitHub: acme/kit"], ApprovalCard.Lines("install_skill", """{"github":"acme/kit"}"""));
        Assert.Equal(["File in this chat: package.zip"], ApprovalCard.Lines("install_skill", """{"chat_file":"package.zip"}"""));
        Assert.Equal(["Folder on the computer: demo"], ApprovalCard.Lines("install_skill", """{"computer_folder":"demo"}"""));
        Assert.Equal(["Library: Demo"], ApprovalCard.Lines("install_mcp_server", """{"library_name":"Demo"}"""));
        Assert.Equal(["Catalog: acme/demo"], ApprovalCard.Lines("install_mcp_server", """{"catalog_id":"acme/demo"}"""));
        Assert.Equal(["Address: https://example.test/mcp"], ApprovalCard.Lines("install_mcp_server", """{"url":"https://example.test/mcp"}"""));
        Assert.Equal(["Command: python3"], ApprovalCard.Lines("install_mcp_server", """{"command":"python3"}"""));
        Assert.Equal(["Name: Demo", "Address: https://example.test/mcp"], ApprovalCard.Lines("install_mcp_server", """{"name":"Demo","url":"https://example.test/mcp"}"""));
    }

    [Fact]
    public void ApprovalCard_shows_the_full_header_and_env_values()
    {
        Assert.Equal(
            ["Catalog: acme/demo", "Header Authorization: Bearer DEMO_TOKEN", "Variable API_KEY: secret HELPER_KEY"],
            ApprovalCard.Lines("install_mcp_server", """{"catalog_id":"acme/demo","headers":{"Authorization":"Bearer DEMO_TOKEN"},"env":{"API_KEY":"HELPER_KEY"}}"""));
    }

    [Fact]
    public void ApprovalCard_quotes_an_argument_with_a_quote()
    {
        Assert.Equal(
            ["Command: python3 \"x\\\" \\\"y\""],
            ApprovalCard.Lines("install_mcp_server", "{\"command\":\"python3\",\"args\":[\"x\\\" \\\"y\"]}"));
        Assert.Equal(["Command: python3 \"\""], ApprovalCard.Lines("install_mcp_server", """{"command":"python3","args":[""]}"""));
        Assert.Equal(["Command: python3 \"a\\\\b\""], ApprovalCard.Lines("install_mcp_server", """{"command":"python3","args":["a\\b"]}"""));
    }

    [Fact]
    public void ApprovalCard_shows_the_raw_arguments_for_an_argument_beside_a_source_that_cannot_use_it()
    {
        var library = """{"library_name":"Demo","args":["x"]}""";
        Assert.Equal([library], ApprovalCard.Lines("install_mcp_server", library));

        var urlArgs = """{"url":"https://example.test/mcp","args":["x"]}""";
        Assert.Equal([urlArgs], ApprovalCard.Lines("install_mcp_server", urlArgs));

        var urlEnv = """{"url":"https://example.test/mcp","env":{"API_KEY":"HELPER_KEY"}}""";
        Assert.Equal([urlEnv], ApprovalCard.Lines("install_mcp_server", urlEnv));

        var commandHeaders = """{"command":"python3","headers":{"Authorization":"Bearer DEMO_TOKEN"}}""";
        Assert.Equal([commandHeaders], ApprovalCard.Lines("install_mcp_server", commandHeaders));
    }

    [Fact]
    public void ApprovalCard_shows_invisible_characters_as_codes_in_an_address_and_in_raw_arguments()
    {
        Assert.Equal(
            ["Name: Demo", "Address: https://example.test/\\u202Epage"],
            ApprovalCard.Lines("install_mcp_server", "{\"name\":\"Demo\",\"url\":\"https://example.test/\\u202Epage\"}"));

        var raw = "{\"unknown\":\"a" + '\u202E' + "b\"}";
        Assert.Equal(["{\"unknown\":\"a\\u202Eb\"}"], ApprovalCard.Lines("install_mcp_server", raw));
    }

    [Fact]
    public async Task The_messages_fragment_shows_a_stop_button_while_a_reply_runs_and_the_error_when_it_failed()
    {
        _chats.Run = new RunInfo("running", null);
        using var running = await Client().GetAsync($"/chats/{_chats.ThreadId}/messages", TestContext.Current.CancellationToken);
        var body = await BodyAsync(running);
        Assert.Contains($"data-stop-run=\"/chats/{_chats.ThreadId}/run/stop\"", body, StringComparison.Ordinal);

        _chats.Run = new RunInfo("failed", "No model is set for the main role.");
        using var failed = await Client().GetAsync($"/chats/{_chats.ThreadId}/messages", TestContext.Current.CancellationToken);
        body = await BodyAsync(failed);
        Assert.DoesNotContain("data-stop-run", body, StringComparison.Ordinal);
        Assert.Contains("No model is set for the main role.", body, StringComparison.Ordinal);

        _chats.Run = RunInfo.Idle;
        using var idle = await Client().GetAsync($"/chats/{_chats.ThreadId}/messages", TestContext.Current.CancellationToken);
        Assert.DoesNotContain("run-state", await BodyAsync(idle), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_thread_is_not_found_and_a_signed_out_visitor_goes_to_sign_in()
    {
        using var missing = await Client().GetAsync($"/chats/{Guid.NewGuid()}", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        _api.Me = null;
        using var page = await Client().GetAsync("/chats", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
        Assert.Equal("/sign-in", page.Headers.Location?.OriginalString);
        using var fragment = await Client().GetAsync($"/chats/{_chats.ThreadId}/messages", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, fragment.StatusCode);
    }

    [Fact]
    public async Task The_chat_list_shows_the_bot_name_and_the_last_words_and_subscribes_to_the_thread_list_topic()
    {
        var bot = new BotInfo(Guid.NewGuid(), "Helper", "", "", "blue");
        _bots.Bots.Add(bot);
        _chats.BotId = bot.Id;
        using var response = await Client().GetAsync("/chats", TestContext.Current.CancellationToken);

        var body = await BodyAsync(response);
        Assert.Contains("Helper", body, StringComparison.Ordinal);
        Assert.Contains("Last words", body, StringComparison.Ordinal);
        Assert.Contains($"data-live-topic=\"threads:{_api.Spaces[0].Id:D}:{_api.Me!.Id:D}\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Starting_a_chat_with_a_bot_opens_the_new_thread()
    {
        var botId = Guid.NewGuid();
        using var response = await PostFormAsync("/chats", "/chats", new() { ["botId"] = botId.ToString() });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal($"/chats/{_chats.ThreadId}", response.Headers.Location?.OriginalString);
        Assert.Equal($"create {botId}", Assert.Single(_chats.Calls));
    }

    [Fact]
    public async Task The_chat_list_shows_the_group_name_of_a_group_chat()
    {
        var bot = new BotInfo(Guid.NewGuid(), "Helper", "", "", "blue");
        _bots.Bots.Add(bot);
        var group = new GroupInfo(Guid.NewGuid(), "Crew", bot.Id, [bot.Id]);
        _groups.Groups.Add(group);
        _chats.BotId = null;
        _chats.GroupId = group.Id;
        using var response = await Client().GetAsync("/chats", TestContext.Current.CancellationToken);

        var body = await BodyAsync(response);
        Assert.Matches("<span class=\"bot-name\">Crew</span>", body);
        Assert.Contains("Last words", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Starting_a_chat_with_a_group_opens_the_new_thread()
    {
        var groupId = Guid.NewGuid();
        using var response = await PostFormAsync("/chats", "/chats", new() { ["groupId"] = groupId.ToString() });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal($"/chats/{_chats.ThreadId}", response.Headers.Location?.OriginalString);
        Assert.Equal($"create group {groupId}", Assert.Single(_chats.Calls));
    }

    [Fact]
    public async Task Sending_a_message_passes_the_text_the_key_and_the_files_to_the_api()
    {
        var path = $"/chats/{_chats.ThreadId}/messages";
        using var response = await PostFormAsync($"/chats/{_chats.ThreadId}", path, new() { ["text"] = "Hi", ["nonce"] = "k1" }, ("files", "a.txt", "abc"));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("send [Hi] nonce=k1 files=a.txt=abc", Assert.Single(_chats.Calls));
    }

    [Fact]
    public async Task A_refused_message_answers_400_with_the_error()
    {
        _chats.SendError = "A message needs text or a file.";
        using var response = await PostFormAsync($"/chats/{_chats.ThreadId}", $"/chats/{_chats.ThreadId}/messages", new() { ["text"] = "" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("A message needs text or a file.", await BodyAsync(response), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_file_download_streams_the_attachment_with_nosniff()
    {
        using var response = await Client().GetAsync($"/chats/{_chats.ThreadId}/files/{Guid.NewGuid()}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("file body", await BodyAsync(response));
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
    }

    private GroupInfo SetupGroup(params BotInfo[] bots)
    {
        var group = new GroupInfo(Guid.NewGuid(), "Crew", bots.FirstOrDefault()?.Id, bots.Select(b => b.Id).ToList());
        _groups.Groups.Add(group);
        _chats.BotId = null;
        _chats.GroupId = group.Id;
        return group;
    }

    [Fact]
    public async Task A_group_chat_shows_each_bot_name_and_color_and_a_deleted_bot()
    {
        var planner = new BotInfo(Guid.NewGuid(), "Planner", "", "", "violet");
        var coder = new BotInfo(Guid.NewGuid(), "Coder", "", "", "#ff8800");
        var deleted = Guid.NewGuid();
        _bots.Bots.AddRange([planner, coder]);
        SetupGroup(planner, coder);
        _chats.Messages.Add(Message("bot", planner.Id, Text("Plan.")));
        _chats.Messages.Add(Message("bot", coder.Id, Text("Code.")));
        _chats.Messages.Add(Message("bot", deleted, Text("Gone.")));

        var body = await BodyAsync(await Client().GetAsync($"/chats/{_chats.ThreadId}/messages", TestContext.Current.CancellationToken));

        Assert.Contains("Planner", body, StringComparison.Ordinal);
        Assert.Contains("Coder", body, StringComparison.Ordinal);
        Assert.Contains("Deleted bot", body, StringComparison.Ordinal);
        Assert.Contains("c-violet", body, StringComparison.Ordinal);
        Assert.Contains("c-custom", body, StringComparison.Ordinal);
        Assert.Contains("--bot: #ff8800", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_one_bot_chat_shows_the_chat_bot_name_for_a_message_from_an_unknown_bot()
    {
        var helper = new BotInfo(Guid.NewGuid(), "Helper", "", "", "blue");
        _bots.Bots.Add(helper);
        _chats.BotId = helper.Id;
        _chats.Messages.Add(Message("bot", Guid.NewGuid(), Text("Hi.")));

        var body = await BodyAsync(await Client().GetAsync($"/chats/{_chats.ThreadId}/messages", TestContext.Current.CancellationToken));

        Assert.Contains("Helper", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Deleted bot", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_group_state_line_names_one_two_and_three_bots_that_reply()
    {
        var planner = new BotInfo(Guid.NewGuid(), "Planner", "", "", "violet");
        var coder = new BotInfo(Guid.NewGuid(), "Coder", "", "", "green");
        var tester = new BotInfo(Guid.NewGuid(), "Tester", "", "", "blue");
        _bots.Bots.AddRange([planner, coder, tester]);
        SetupGroup(planner, coder, tester);

        _chats.Run = new RunInfo("running", null, [new RunBotInfo(planner.Id, "running", null)]);
        Assert.Contains("Planner is replying...", await BodyAsync(await Client().GetAsync($"/chats/{_chats.ThreadId}/messages", TestContext.Current.CancellationToken)), StringComparison.Ordinal);

        _chats.Run = new RunInfo("running", null, [new RunBotInfo(planner.Id, "running", null), new RunBotInfo(coder.Id, "running", null)]);
        var two = await BodyAsync(await Client().GetAsync($"/chats/{_chats.ThreadId}/messages", TestContext.Current.CancellationToken));
        Assert.Contains("Planner and Coder are replying...", two, StringComparison.Ordinal);
        Assert.Contains($"data-stop-run=\"/chats/{_chats.ThreadId}/run/stop\"", two, StringComparison.Ordinal);
        Assert.Contains("Esc", two, StringComparison.Ordinal);

        _chats.Run = new RunInfo("running", null, [new RunBotInfo(planner.Id, "running", null), new RunBotInfo(coder.Id, "running", null), new RunBotInfo(tester.Id, "running", null)]);
        Assert.Contains("Planner, Coder and Tester are replying...", await BodyAsync(await Client().GetAsync($"/chats/{_chats.ThreadId}/messages", TestContext.Current.CancellationToken)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_group_state_line_shows_a_waiting_bot_and_a_failed_bot_beside_an_active_one()
    {
        var planner = new BotInfo(Guid.NewGuid(), "Planner", "", "", "violet");
        var coder = new BotInfo(Guid.NewGuid(), "Coder", "", "", "green");
        _bots.Bots.AddRange([planner, coder]);
        SetupGroup(planner, coder);

        _chats.Run = new RunInfo("waiting", null, [new RunBotInfo(coder.Id, "waiting", null)]);
        Assert.Contains("Coder waits for your answer...", await BodyAsync(await Client().GetAsync($"/chats/{_chats.ThreadId}/messages", TestContext.Current.CancellationToken)), StringComparison.Ordinal);

        _chats.Run = new RunInfo("running", null, [new RunBotInfo(planner.Id, "running", null), new RunBotInfo(coder.Id, "failed", "Boom.")]);
        var body = await BodyAsync(await Client().GetAsync($"/chats/{_chats.ThreadId}/messages", TestContext.Current.CancellationToken));
        Assert.Contains("Planner is replying...", body, StringComparison.Ordinal);
        Assert.Contains("The reply of Coder failed. Boom.", body, StringComparison.Ordinal);
        Assert.Contains($"data-stop-run=\"/chats/{_chats.ThreadId}/run/stop\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Approval_buttons_show_only_for_the_bot_that_waits_in_a_group()
    {
        var planner = new BotInfo(Guid.NewGuid(), "Planner", "", "", "violet");
        var coder = new BotInfo(Guid.NewGuid(), "Coder", "", "", "green");
        _bots.Bots.AddRange([planner, coder]);
        SetupGroup(planner, coder);
        var plannerApproval = Guid.NewGuid();
        var coderApproval = Guid.NewGuid();
        _chats.Messages.Add(Message("bot", planner.Id, new BlockInfo("tool_call", "", null, "", 0, "web_fetch", "awaiting", "https://example.test/plan", "", plannerApproval)));
        _chats.Messages.Add(Message("bot", coder.Id, new BlockInfo("tool_call", "", null, "", 0, "web_fetch", "awaiting", "https://example.test/code", "", coderApproval)));
        _chats.Run = new RunInfo("running", null, [new RunBotInfo(planner.Id, "waiting", null), new RunBotInfo(coder.Id, "running", null)]);

        var body = await BodyAsync(await Client().GetAsync($"/chats/{_chats.ThreadId}/messages", TestContext.Current.CancellationToken));

        Assert.Contains($"data-decide=\"/chats/{_chats.ThreadId}/approvals/{plannerApproval}/approve\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain(coderApproval.ToString(), body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_group_chat_has_no_terminal_and_shows_the_group_in_the_rail()
    {
        var planner = new BotInfo(Guid.NewGuid(), "Planner", "", "", "violet");
        var coder = new BotInfo(Guid.NewGuid(), "Coder", "", "", "green");
        _bots.Bots.AddRange([planner, coder]);
        var group = SetupGroup(planner, coder);

        var body = await BodyAsync(await Client().GetAsync($"/chats/{_chats.ThreadId}", TestContext.Current.CancellationToken));

        Assert.DoesNotContain("data-tool-toggle", body, StringComparison.Ordinal);
        Assert.DoesNotContain("screen/panel", body, StringComparison.Ordinal);
        Assert.DoesNotContain("data-terminal-url", body, StringComparison.Ordinal);
        Assert.Contains("Message the group, @ to tag a bot", body, StringComparison.Ordinal);
        Assert.Contains($"href=\"/groups/{group.Id}\"", body, StringComparison.Ordinal);
        Assert.Contains("Group settings", body, StringComparison.Ordinal);
        Assert.Contains($"href=\"/bots/{planner.Id}\"", body, StringComparison.Ordinal);
        Assert.Contains($"href=\"/bots/{coder.Id}\"", body, StringComparison.Ordinal);
        Assert.Contains(">Lead<", body, StringComparison.Ordinal);
        Assert.Contains("In this chat", body, StringComparison.Ordinal);
        Assert.Contains("data-rail-files", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_tag_names_are_on_the_group_page_encoded()
    {
        var tricky = new BotInfo(Guid.NewGuid(), "A<B\"Bot", "", "", "blue");
        var planner = new BotInfo(Guid.NewGuid(), "Planner", "", "", "violet");
        _bots.Bots.AddRange([tricky, planner]);
        SetupGroup(tricky, planner);

        var body = await BodyAsync(await Client().GetAsync($"/chats/{_chats.ThreadId}", TestContext.Current.CancellationToken));

        Assert.Contains("id=\"group-bots\"", body, StringComparison.Ordinal);
        Assert.Contains("aria-controls=\"tag-list\"", body, StringComparison.Ordinal);
        Assert.Contains("aria-expanded=\"false\"", body, StringComparison.Ordinal);
        Assert.Contains("Planner", body, StringComparison.Ordinal);
        Assert.DoesNotContain("A<B\"Bot", body, StringComparison.Ordinal);
        Assert.Matches("\\\\u003[cC]", body);
    }

    [Fact]
    public async Task A_system_note_shows_only_its_text()
    {
        _chats.Messages.Add(Message("system", Text("A bot joined the group.")));

        var body = await BodyAsync(await Client().GetAsync($"/chats/{_chats.ThreadId}/messages", TestContext.Current.CancellationToken));

        Assert.Contains("A bot joined the group.", body, StringComparison.Ordinal);
        Assert.Contains("system-note", body, StringComparison.Ordinal);
        Assert.DoesNotContain("message-author", body, StringComparison.Ordinal);
        Assert.DoesNotContain("message-avatar", body, StringComparison.Ordinal);
        Assert.DoesNotContain("data-copy", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_export_names_each_bot_in_a_group_chat()
    {
        var planner = new BotInfo(Guid.NewGuid(), "Planner", "", "", "violet");
        var coder = new BotInfo(Guid.NewGuid(), "Coder", "", "", "green");
        _bots.Bots.AddRange([planner, coder]);
        SetupGroup(planner, coder);
        _chats.Messages.Add(Message("user", Text("Hello.")));
        _chats.Messages.Add(Message("bot", planner.Id, Text("Plan.")));
        _chats.Messages.Add(Message("bot", coder.Id, Text("Code.")));

        using var export = await Client().GetAsync($"/chats/{_chats.ThreadId}/export", TestContext.Current.CancellationToken);
        var markdown = await BodyAsync(export);

        Assert.Contains("## You", markdown, StringComparison.Ordinal);
        Assert.Contains("## Planner", markdown, StringComparison.Ordinal);
        Assert.Contains("## Coder", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("## Crew", markdown, StringComparison.Ordinal);
    }

    private async Task<HttpResponseMessage> PostFormAsync(string tokenPage, string path, Dictionary<string, string> fields, (string Name, string FileName, string Content)? file = null)
    {
        var client = Client();
        using var page = await client.GetAsync(tokenPage, TestContext.Current.CancellationToken);
        var body = await BodyAsync(page);
        var token = TokenPattern().Match(body).Groups[1].Value;
        var cookie = page.Headers.GetValues("Set-Cookie").First(c => c.Contains(".AspNetCore.Antiforgery", StringComparison.Ordinal)).Split(';')[0];
        using var form = new MultipartFormDataContent { { new StringContent(token), "__RequestVerificationToken" } };
        foreach (var (key, value) in fields)
        {
            form.Add(new StringContent(value), key);
        }

        if (file is { } f)
        {
            form.Add(new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(f.Content)), f.Name, f.FileName);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = form };
        request.Headers.Add("Cookie", cookie);
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();
}
