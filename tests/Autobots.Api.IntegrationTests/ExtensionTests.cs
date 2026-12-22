using System.Net;
using Autobots.Agent;
using Autobots.Agent.Extensions;
using Autobots.Agent.Integrations;
using Autobots.Agent.Skills;
using Autobots.Agent.Tools;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Autobots.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;

namespace Autobots.Api.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public sealed class ExtensionTests(ApiFixture api)
{
    private const string Sha = "0123456789abcdef0123456789abcdef01234567";
    private const string Tree = "89abcdef0123456789abcdef0123456789abcdef";

    private sealed class FakePublicServer : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private FakePublicServer(WebApplication app, string address)
        {
            _app = app;
            Address = address;
        }

        public string Address { get; }

        public List<string> Seen { get; } = [];

        public string RegistryBody { get; set; } = """{"servers":[]}""";

        public int RegistryStatus { get; set; } = 200;

        public string FirstSearchBody { get; set; } = """{"items":[]}""";

        public string SecondSearchBody { get; set; } = """{"items":[]}""";

        public static async Task<FakePublicServer> StartAsync()
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();
            FakePublicServer? server = null;
            void Record(HttpContext http) => server!.Seen.Add($"{http.Request.Path}{http.Request.QueryString}");
            app.MapGet("/v0.1/servers", (HttpContext http) =>
            {
                Record(http);
                return Results.Text(server!.RegistryBody, "application/json", statusCode: server.RegistryStatus);
            });
            app.MapGet("/repos/anthropics/skills/commits", (HttpContext http) =>
            {
                Record(http);
                return Results.Text($"[{{\"sha\":\"{Sha}\",\"commit\":{{\"tree\":{{\"sha\":\"{Tree}\"}}}}}}]", "application/json");
            });
            app.MapGet($"/repos/anthropics/skills/git/trees/{Tree}", (HttpContext http) =>
            {
                Record(http);
                return Results.Text("""
                    {"truncated":false,"tree":[
                      {"path":"skills/demo/SKILL.md","type":"blob","mode":"100644","size":10},
                      {"path":"skills/demo/notes.md","type":"blob","mode":"100644","size":10},
                      {"path":"skills/demo-link/SKILL.md","type":"blob","mode":"120000","size":10},
                      {"path":"skills/other/SKILL.md","type":"blob","mode":"100644","size":10}
                    ]}
                    """, "application/json");
            });
            app.MapGet("/search/repositories", (HttpContext http) =>
            {
                Record(http);
                return Results.Text(http.Request.QueryString.Value?.Contains("topic:claude-skills", StringComparison.Ordinal) == true ? server!.FirstSearchBody : server!.SecondSearchBody, "application/json");
            });
            await app.StartAsync();
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            server = new FakePublicServer(app, address);
            return server;
        }

        public async ValueTask DisposeAsync() => await _app.DisposeAsync();
    }

    private async Task<(HttpClient Client, Guid SpaceId, Guid BotId)> NewSpaceBotAsync(bool usesComputer = false)
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = Guid.Parse((await client.GetTokenAsync("/api/spaces")).Items().First().Prop("id").Str()!);
        var bot = await client.PostJsonAsync($"/api/spaces/{spaceId}/bots", new { name = "Helper", instructions = "Be brief.", color = "blue", usesComputer });
        var botId = Guid.Parse((await bot.Content.ReadTokenAsync()).Prop("id").Str()!);
        return (client, spaceId, botId);
    }

    private async Task<ExtensionFindResult> FindAsync(Guid spaceId, Guid botId, string kind, string query)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var finder = scope.ServiceProvider.GetRequiredService<ExtensionFinder>();
        return await finder.FindAsync(spaceId, botId, kind, query, CancellationToken.None);
    }

    private async Task AddSkillAsync(Guid spaceId, Guid botId, string name, string description, bool attach)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var skill = new Skill { SpaceId = spaceId, Name = name, Description = description, Instructions = "Do it.", Files = new JArray() };
        db.Skills.Add(skill);
        await db.SaveChangesAsync();
        if (attach)
        {
            db.BotSkills.Add(new BotSkill { BotId = botId, SkillId = skill.Id });
            await db.SaveChangesAsync();
        }
    }

    private async Task AddIntegrationAsync(Guid spaceId, Guid botId, string name, bool attach)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var integration = new Integration { SpaceId = spaceId, Name = name, Transport = "http", Url = "https://secret.example/mcp", EncryptedConfig = "should-not-leak" };
        db.Integrations.Add(integration);
        await db.SaveChangesAsync();
        if (attach)
        {
            db.BotIntegrations.Add(new BotIntegration { BotId = botId, IntegrationId = integration.Id });
            await db.SaveChangesAsync();
        }
    }

    private (McpOptions Mcp, SkillOptions Skills, GitHubImportOptions GitHub) Options() => (
        api.Services.GetRequiredService<McpOptions>(),
        api.Services.GetRequiredService<SkillOptions>(),
        api.Services.GetRequiredService<GitHubImportOptions>());

    private static void Restore(McpOptions mcp, SkillOptions skills, GitHubImportOptions github)
    {
        mcp.RegistryUrl = "";
        skills.PublicSearch = false;
        (github.ApiUrl, github.RawUrl) = (new GitHubImportOptions().ApiUrl, new GitHubImportOptions().RawUrl);
    }

    [Fact]
    public async Task The_library_result_says_the_bot_has_it_and_a_library_integration_shows_only_the_name()
    {
        var (_, spaceId, botId) = await NewSpaceBotAsync();
        await AddSkillAsync(spaceId, botId, "Attached Greeter", "Says hello.", attach: true);
        await AddSkillAsync(spaceId, botId, "Free Greeter", "Says hello.", attach: false);
        await AddIntegrationAsync(spaceId, botId, "Secret Server", attach: true);

        var skills = await FindAsync(spaceId, botId, "skill", "greeter");
        Assert.Equal(2, skills.Results.Count);
        Assert.True(skills.Results.Single(r => r.Name == "Attached Greeter").HasIt);
        var free = skills.Results.Single(r => r.Name == "Free Greeter");
        Assert.False(free.HasIt);
        Assert.Equal("install_skill", free.InstallTool);
        Assert.Equal("Free Greeter", (string?)free.InstallArguments["library_name"]);

        var servers = await FindAsync(spaceId, botId, "server", "secret");
        var server = Assert.Single(servers.Results);
        Assert.Equal("Secret Server", server.Name);
        Assert.Equal("", server.Description);
        Assert.Equal("library", server.Source);
        Assert.True(server.HasIt);
        Assert.Equal("install_mcp_server", server.InstallTool);
        Assert.Equal("Secret Server", (string?)server.InstallArguments["library_name"]);
    }

    [Fact]
    public async Task The_sources_come_in_order_library_then_catalog_then_registry()
    {
        await using var fake = await FakePublicServer.StartAsync();
        fake.RegistryBody = """
            {"servers":[{"server":{"name":"Slack Registry","description":"Registry Slack.","repository":{"url":"https://github.com/acme/slack"},"remotes":[{"type":"streamable-http","url":"https://example.com/mcp"}],"packages":[]}}]}
            """;
        var (mcp, _, _) = Options();
        mcp.RegistryUrl = fake.Address;
        try
        {
            var (_, spaceId, botId) = await NewSpaceBotAsync();
            await AddIntegrationAsync(spaceId, botId, "Slack Clone", attach: false);

            var found = await FindAsync(spaceId, botId, "server", "slack");

            Assert.Equal(["Slack Clone", "Slack", "Slack Registry"], found.Results.Select(r => r.Name));
            Assert.Equal(["library", "catalog", "https://github.com/acme/slack"], found.Results.Select(r => r.Source));
            var library = Assert.Single(found.Results, r => r.Name == "Slack Clone");
            Assert.Equal("install_mcp_server", library.InstallTool);
            Assert.Equal("Slack Clone", (string?)library.InstallArguments["library_name"]);
            Assert.DoesNotContain("https://secret.example/mcp", library.InstallArguments.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("should-not-leak", library.InstallArguments.ToString(), StringComparison.Ordinal);
            var catalog = Assert.Single(found.Results, r => r.Name == "Slack");
            Assert.Equal("install_mcp_server", catalog.InstallTool);
            Assert.Equal("slack", (string?)catalog.InstallArguments["catalog_id"]);
            Assert.Equal("install_mcp_server", found.Results[2].InstallTool);
        }
        finally
        {
            Restore(mcp, Options().Skills, Options().GitHub);
        }
    }

    [Fact]
    public async Task A_remote_server_and_an_npm_package_give_the_correct_arguments()
    {
        await using var fake = await FakePublicServer.StartAsync();
        fake.RegistryBody = """
            {"servers":[
              {"server":{"name":"Demo Remote","description":"Remote demo server.","repository":{"url":"https://github.com/acme/remote"},
                "remotes":[{"type":"streamable-http","url":"https://example.com/mcp","headers":[{"name":"X-Key","isRequired":true,"isSecret":true},{"name":"X-Opt","isRequired":false}]}],
                "packages":[]}},
              {"server":{"name":"Demo Npm","description":"Npm demo server.",
                "remotes":[],
                "packages":[{"registryType":"npm","identifier":"@acme/demo","version":"1.2.3","transport":{"type":"stdio"},"environmentVariables":[{"name":"DEMO_KEY","isRequired":true,"isSecret":true},{"name":"OPT","isRequired":false}]}]}}
            ]}
            """;
        var (mcp, skills, github) = Options();
        mcp.RegistryUrl = fake.Address;
        try
        {
            var (_, spaceId, botId) = await NewSpaceBotAsync(usesComputer: true);

            var found = await FindAsync(spaceId, botId, "server", "demo");

            Assert.Equal(2, found.Results.Count);
            var remote = found.Results[0];
            Assert.Equal("install_mcp_server", remote.InstallTool);
            Assert.Equal("Demo Remote", (string?)remote.InstallArguments["name"]);
            Assert.Equal("https://example.com/mcp", (string?)remote.InstallArguments["url"]);
            Assert.Null(remote.InstallArguments["transport"]);
            Assert.Equal(["X-Key"], remote.RequiredHeaders);
            var npm = found.Results[1];
            Assert.Equal("install_mcp_server", npm.InstallTool);
            Assert.Equal("Demo Npm", (string?)npm.InstallArguments["name"]);
            Assert.Equal("npx", (string?)npm.InstallArguments["command"]);
            Assert.Equal(["-y", "@acme/demo@1.2.3"], npm.InstallArguments["args"]!.Select(a => (string)a!));
            Assert.Null(npm.InstallArguments["transport"]);
            Assert.Equal(["DEMO_KEY"], npm.RequiredVariables);
        }
        finally
        {
            Restore(mcp, skills, github);
        }
    }

    [Fact]
    public async Task The_stdio_catalog_row_and_the_package_results_need_a_bot_with_a_computer()
    {
        await using var fake = await FakePublicServer.StartAsync();
        fake.RegistryBody = """
            {"servers":[{"server":{"name":"Demo Npm","description":"Npm demo server.","remotes":[],"packages":[{"registryType":"npm","identifier":"@acme/demo","version":"1.2.3","transport":{"type":"stdio"}}]}}]}
            """;
        var (mcp, skills, github) = Options();
        var allowStdio = mcp.AllowStdio;
        mcp.RegistryUrl = fake.Address;
        mcp.AllowStdio = false;
        try
        {
            var (_, spaceId, botId) = await NewSpaceBotAsync(usesComputer: true);

            var catalog = Assert.Single((await FindAsync(spaceId, botId, "server", "everything")).Results, r => r.Source == "catalog");
            Assert.Equal("Everything (test server)", catalog.Name);
            Assert.Equal("everything", (string?)catalog.InstallArguments["catalog_id"]);

            var npm = Assert.Single((await FindAsync(spaceId, botId, "server", "demo")).Results);
            Assert.Equal("npx", (string?)npm.InstallArguments["command"]);

            var (__, _, plainBotId) = await NewSpaceBotAsync();
            Assert.Empty((await FindAsync(spaceId, plainBotId, "server", "everything")).Results);
            Assert.Empty((await FindAsync(spaceId, plainBotId, "server", "demo")).Results);
        }
        finally
        {
            mcp.AllowStdio = allowStdio;
            Restore(mcp, skills, github);
        }
    }

    [Fact]
    public async Task A_bad_identifier_an_http_address_and_a_wrong_field_type_are_left_out()
    {
        await using var fake = await FakePublicServer.StartAsync();
        fake.RegistryBody = """
            {"servers":[
              {"server":{"name":"Bad Package","description":"Bad identifier.","remotes":[],"packages":[{"registryType":"npm","identifier":"bad;rm","version":"1.0","transport":{"type":"stdio"}}]}},
              {"server":{"name":"Bad Version","description":"Bad version.","remotes":[],"packages":[{"registryType":"pypi","identifier":"good-pkg","version":"1;bad","transport":{"type":"stdio"}}]}},
              {"server":{"name":"Plain Http","description":"Plain http.","remotes":[{"type":"streamable-http","url":"http://example.com/mcp"}],"packages":[]}},
              {"server":{"name":"Wrong Types","description":123,"remotes":"oops","packages":{"registryType":"npm"}}},
              {"server":{"name":42,"description":"Number name.","remotes":[{"type":"streamable-http","url":"https://example.com/mcp"}],"packages":[]}}
            ]}
            """;
        var (mcp, skills, github) = Options();
        mcp.RegistryUrl = fake.Address;
        try
        {
            var (_, spaceId, botId) = await NewSpaceBotAsync();

            var found = await FindAsync(spaceId, botId, "server", "bad");

            Assert.Empty(found.Results);
            Assert.Empty(found.FailedSources);
        }
        finally
        {
            Restore(mcp, skills, github);
        }
    }

    [Fact]
    public async Task The_registry_down_keeps_the_catalog_result_and_names_the_source()
    {
        await using var fake = await FakePublicServer.StartAsync();
        fake.RegistryStatus = 500;
        var (mcp, skills, github) = Options();
        mcp.RegistryUrl = fake.Address;
        try
        {
            var (_, spaceId, botId) = await NewSpaceBotAsync();

            var found = await FindAsync(spaceId, botId, "server", "slack");

            Assert.Equal(["Slack"], found.Results.Select(r => r.Name));
            Assert.Equal(["MCP Registry"], found.FailedSources);
        }
        finally
        {
            Restore(mcp, skills, github);
        }
    }

    [Fact]
    public async Task An_empty_registry_url_and_public_search_off_send_no_request()
    {
        await using var fake = await FakePublicServer.StartAsync();
        var (mcp, skills, github) = Options();
        mcp.RegistryUrl = "";
        skills.PublicSearch = false;
        github.ApiUrl = fake.Address;
        try
        {
            var (_, spaceId, botId) = await NewSpaceBotAsync();
            await AddSkillAsync(spaceId, botId, "Local Skill", "Local.", attach: false);

            var servers = await FindAsync(spaceId, botId, "server", "slack");
            var foundSkills = await FindAsync(spaceId, botId, "skill", "local");

            Assert.Equal(["Slack"], servers.Results.Select(r => r.Name));
            Assert.Equal(["Local Skill"], foundSkills.Results.Select(r => r.Name));
            Assert.Empty(fake.Seen);
        }
        finally
        {
            Restore(mcp, skills, github);
        }
    }

    [Fact]
    public async Task The_skill_catalog_finds_a_folder_and_the_request_has_only_the_query()
    {
        await using var fake = await FakePublicServer.StartAsync();
        var (_, skills, github) = Options();
        skills.PublicSearch = true;
        github.ApiUrl = fake.Address;
        try
        {
            var (_, spaceId, botId) = await NewSpaceBotAsync();

            var found = await FindAsync(spaceId, botId, "skill", "demo");

            var result = Assert.Single(found.Results);
            Assert.Equal("demo", result.Name);
            Assert.Equal($"https://github.com/anthropics/skills/tree/{Sha}/skills/demo", result.Source);
            Assert.Equal("install_skill", result.InstallTool);
            Assert.Equal(result.Source, (string?)result.InstallArguments["github"]);
            Assert.DoesNotContain(fake.Seen, s => s.StartsWith("/search/repositories", StringComparison.Ordinal));
            Assert.All(fake.Seen, s => Assert.DoesNotContain(spaceId.ToString(), s, StringComparison.Ordinal));
            Assert.All(fake.Seen, s => Assert.DoesNotContain(botId.ToString(), s, StringComparison.Ordinal));
        }
        finally
        {
            Restore(Options().Mcp, skills, github);
        }
    }

    [Fact]
    public async Task GitHub_search_runs_only_when_other_sources_give_no_result_and_the_second_try_finds_the_repo()
    {
        await using var fake = await FakePublicServer.StartAsync();
        fake.SecondSearchBody = """
            {"items":[{"full_name":"acme/zzskill","description":"A zz skill.","stargazers_count":42}]}
            """;
        var (mcp, skills, github) = Options();
        skills.PublicSearch = true;
        github.ApiUrl = fake.Address;
        try
        {
            var (_, spaceId, botId) = await NewSpaceBotAsync();

            var found = await FindAsync(spaceId, botId, "skill", "zzskill");

            var result = Assert.Single(found.Results);
            Assert.Equal("acme/zzskill", result.Name);
            Assert.Equal("install_skill", result.InstallTool);
            Assert.Equal("acme/zzskill", (string?)result.InstallArguments["github"]);
            Assert.Equal(42, result.Stars);
            var searches = fake.Seen.Where(s => s.StartsWith("/search/repositories", StringComparison.Ordinal)).ToList();
            Assert.Equal(2, searches.Count);
            Assert.Contains("q=zzskill+topic:claude-skills", searches[0], StringComparison.Ordinal);
            Assert.Contains("q=zzskill+skill+in:name,description", searches[1], StringComparison.Ordinal);
            Assert.All(searches, s => Assert.DoesNotContain(spaceId.ToString(), s, StringComparison.Ordinal));
            Assert.All(searches, s => Assert.DoesNotContain(botId.ToString(), s, StringComparison.Ordinal));
        }
        finally
        {
            Restore(mcp, skills, github);
        }
    }

    [Fact]
    public async Task The_tool_shows_the_catalog_result_and_the_failed_source()
    {
        await using var fake = await FakePublicServer.StartAsync();
        fake.RegistryStatus = 500;
        var (mcp, skills, github) = Options();
        mcp.RegistryUrl = fake.Address;
        try
        {
            var (client, _, _) = await TestAccounts.SignUpAsync(api);
            var spaceId = (await client.GetTokenAsync("/api/spaces")).Items().First().Prop("id").Str()!;
            var bot = await client.PostJsonAsync($"/api/spaces/{spaceId}/bots", new { name = "Helper", instructions = "Be brief.", color = "blue" });
            var botId = (await bot.Content.ReadTokenAsync()).Prop("id").Str()!;
            var thread = await client.PostJsonAsync($"/api/spaces/{spaceId}/threads", new { botId });
            var threadId = Guid.Parse((await thread.Content.ReadTokenAsync()).Prop("id").Str()!);
            api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index == 0
                ? FakeModel.ToolCall("find_extensions", new() { ["kind"] = "server", ["query"] = "slack" })
                : FakeModel.Text($"Result: {ToolTests.ResultOf(call)}");

            var response = await client.PostJsonAsync($"/api/spaces/{spaceId}/threads/{threadId}/messages", new { text = "Find slack." });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            await api.Services.GetRequiredService<RunHost>().WhenIdleAsync();

            var messages = await client.GetTokenAsync($"/api/spaces/{spaceId}/threads/{threadId}/messages");
            var call = messages.Items().SelectMany(m => m.Prop("blocks").Items()).Single(b => b.Prop("type").Str() == "tool_call");
            Assert.Equal("find_extensions", call.Prop("name").Str());
            Assert.Equal("done", call.Prop("status").Str());
            var result = call.Prop("result").Str()!;
            Assert.Contains("Slack", result, StringComparison.Ordinal);
            Assert.Contains("MCP Registry did not answer.", result, StringComparison.Ordinal);
        }
        finally
        {
            Restore(mcp, skills, github);
        }
    }

    [Fact]
    public async Task A_registry_name_uses_the_part_after_the_last_slash_and_at_most_80_characters()
    {
        await using var fake = await FakePublicServer.StartAsync();
        var longPart = new string('a', 100);
        fake.RegistryBody = new JObject
        {
            ["servers"] = new JArray
            {
                new JObject
                {
                    ["server"] = new JObject
                    {
                        ["name"] = "io.github.owner/" + longPart,
                        ["description"] = "Long demo.",
                        ["repository"] = new JObject { ["url"] = "https://github.com/acme/long" },
                        ["remotes"] = new JArray { new JObject { ["type"] = "streamable-http", ["url"] = "https://example.com/mcp" } },
                        ["packages"] = new JArray(),
                    },
                },
            },
        }.ToString();
        var (mcp, skills, github) = Options();
        mcp.RegistryUrl = fake.Address;
        try
        {
            var (_, spaceId, botId) = await NewSpaceBotAsync();
            var found = await FindAsync(spaceId, botId, "server", "zzlong");
            var result = Assert.Single(found.Results);
            Assert.Equal(new string('a', 80), result.Name);
            Assert.Equal("install_mcp_server", result.InstallTool);
            Assert.Equal(new string('a', 80), (string?)result.InstallArguments["name"]);
            Assert.Equal("https://example.com/mcp", (string?)result.InstallArguments["url"]);
        }
        finally
        {
            Restore(mcp, skills, github);
        }
    }

    [Fact]
    public async Task The_tool_removes_format_characters_from_public_text()
    {
        await using var fake = await FakePublicServer.StartAsync();
        var format = "\u202E";
        fake.RegistryBody = new JObject
        {
            ["servers"] = new JArray
            {
                new JObject
                {
                    ["server"] = new JObject
                    {
                        ["name"] = "Demo" + format + "Server",
                        ["description"] = "Hidden" + format + "text",
                        ["remotes"] = new JArray { new JObject { ["type"] = "streamable-http", ["url"] = "https://example.com/mcp" } },
                        ["packages"] = new JArray(),
                    },
                },
            },
        }.ToString();
        var (mcp, skills, github) = Options();
        mcp.RegistryUrl = fake.Address;
        try
        {
            var (_, spaceId, botId) = await NewSpaceBotAsync();
            await using var scope = api.Services.CreateAsyncScope();
            var tool = scope.ServiceProvider.GetServices<ITool>().Single(t => t.Definition.Name == "find_extensions");
            var context = new ToolContext(scope.ServiceProvider, spaceId, botId, Guid.NewGuid(), Guid.NewGuid());
            var output = await tool.RunAsync(new JObject { ["kind"] = "server", ["query"] = "demo" }, context, CancellationToken.None);
            Assert.DoesNotContain(format, output.Text, StringComparison.Ordinal);
            Assert.Contains("Demo Server", output.Text, StringComparison.Ordinal);
            Assert.Contains("Hidden text", output.Text, StringComparison.Ordinal);
            Assert.Contains("Install: install_mcp_server", output.Text, StringComparison.Ordinal);
        }
        finally
        {
            Restore(mcp, skills, github);
        }
    }
}
