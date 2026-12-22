extern alias AutobotsCli;

using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Autobots.Serialization;
using AutobotsCli::Autobots.Cli;

namespace Autobots.Api.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public sealed class CliInstallTests(ApiFixture api)
{
    private const string SkillText = "---\nname: greeter\ndescription: \"Says hello.\"\n---\nSay hello to the person.\n";

    private static async Task<(Guid Id, string Secret)> CreateKeyAsync(HttpClient client, string name = "CLI")
    {
        var response = await client.PostJsonAsync("/api/api-keys", new { name }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadTokenAsync(TestContext.Current.CancellationToken);
        return (body.Prop("id").Guid(), body.Prop("secret").Str()!);
    }

    private async Task<(HttpClient Client, AutobotsApi Cli)> NewAccountAsync()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var (_, secret) = await CreateKeyAsync(client);
        return (client, new AutobotsApi(api.Instance.Server.BaseAddress.ToString(), secret, api.Instance.Server.CreateHandler()));
    }

    private static async Task<string> FirstSpaceIdAsync(HttpClient client) =>
        (await client.GetTokenAsync("/api/spaces")).Items().First().Prop("id").Str()!;

    private static async Task<string> CreateBotAsync(HttpClient client, string spaceId, string name = "Helper", bool usesComputer = false)
    {
        var response = await client.PostJsonAsync($"/api/spaces/{spaceId}/bots", new { name, instructions = "Be brief.", color = "blue", usesComputer });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadTokenAsync()).Prop("id").Str()!;
    }

    private static string MakeSkillFolder(params (string Relative, string Content)[] files)
    {
        var root = Path.Combine(Path.GetTempPath(), "autobots-cli-test-" + Guid.NewGuid().ToString("N"));
        foreach (var (relative, content) in files)
        {
            var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }

        return root;
    }

    private static byte[] MakeZip(params (string Path, string Content)[] files)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            foreach (var (path, content) in files)
            {
                var entry = archive.CreateEntry(path);
                using var entryStream = entry.Open();
                var bytes = Encoding.UTF8.GetBytes(content);
                entryStream.Write(bytes, 0, bytes.Length);
            }
        }

        return stream.ToArray();
    }

    [Fact]
    public async Task A_folder_install_reaches_the_bot_and_the_lists_show_it()
    {
        var (client, cli) = await NewAccountAsync();
        using (cli)
        {
            var spaceId = await FirstSpaceIdAsync(client);
            var spaceName = (await client.GetTokenAsync("/api/spaces")).Items().First().Prop("name").Str()!;
            var botId = await CreateBotAsync(client, spaceId);
            var folder = MakeSkillFolder(("SKILL.md", SkillText), ("notes.md", "Notes."));
            var output = new StringWriter();
            var errors = new StringWriter();
            try
            {
                var code = await SkillsCommand.RunAsync(cli, folder, "Helper", null, output, errors, TestContext.Current.CancellationToken);

                Assert.Equal(0, code);
                Assert.Contains("greeter", output.ToString(), StringComparison.Ordinal);
                Assert.Empty(errors.ToString());
                var skills = (await client.GetTokenAsync($"/api/spaces/{spaceId}/skills")).Items().Single();
                Assert.Equal("greeter", skills.Prop("name").Str());
                Assert.Equal([botId], skills.Prop("botIds").Items().Select(i => i.Str()));

                var list = new StringWriter();
                Assert.Equal(0, await SkillsCommand.RunAsync(cli, null, list, TestContext.Current.CancellationToken));
                Assert.Contains($"{spaceName} / greeter - Says hello.", list.ToString(), StringComparison.Ordinal);

                var created = await client.PostJsonAsync($"/api/spaces/{spaceId}/integrations", new { name = "Demo", transport = "http", url = "https://example.com/mcp" });
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);
                var computer = await client.PostJsonAsync($"/api/spaces/{spaceId}/integrations", new { name = "Local", transport = "computer", command = "python3" });
                Assert.Equal(HttpStatusCode.Created, computer.StatusCode);
                var servers = new StringWriter();
                Assert.Equal(0, await McpCommand.RunAsync(cli, null, servers, TestContext.Current.CancellationToken));
                Assert.Contains($"{spaceName} / Demo - https://example.com/mcp", servers.ToString(), StringComparison.Ordinal);
                Assert.Contains($"{spaceName} / Local - on the computer of the bot", servers.ToString(), StringComparison.Ordinal);
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    [Fact]
    public async Task A_zip_install_reaches_the_bot()
    {
        var (client, cli) = await NewAccountAsync();
        using (cli)
        {
            var spaceId = await FirstSpaceIdAsync(client);
            var botId = await CreateBotAsync(client, spaceId);
            var zipPath = Path.Combine(Path.GetTempPath(), "autobots-cli-test-" + Guid.NewGuid().ToString("N") + ".zip");
            File.WriteAllBytes(zipPath, MakeZip(("greet/SKILL.md", SkillText), ("greet/notes.md", "Notes.")));
            try
            {
                var code = await SkillsCommand.RunAsync(cli, zipPath, "Helper", null, new StringWriter(), new StringWriter(), TestContext.Current.CancellationToken);

                Assert.Equal(0, code);
                var skills = (await client.GetTokenAsync($"/api/spaces/{spaceId}/skills")).Items().Single();
                Assert.Equal([botId], skills.Prop("botIds").Items().Select(i => i.Str()));
            }
            finally
            {
                File.Delete(zipPath);
            }
        }
    }

    [Fact]
    public async Task A_folder_without_a_skill_file_gives_an_error_and_adds_nothing()
    {
        var (client, cli) = await NewAccountAsync();
        using (cli)
        {
            var spaceId = await FirstSpaceIdAsync(client);
            var folder = MakeSkillFolder(("readme.md", "Hello."));
            try
            {
                var error = await Assert.ThrowsAsync<CliException>(() =>
                    SkillsCommand.RunAsync(cli, folder, null, null, new StringWriter(), new StringWriter(), TestContext.Current.CancellationToken));

                Assert.Contains("SKILL.md", error.Message, StringComparison.Ordinal);
                Assert.Empty((await client.GetTokenAsync($"/api/spaces/{spaceId}/skills")).Items());
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    [Fact]
    public async Task A_name_that_exists_gives_exit_code_1_and_the_reason()
    {
        var (client, cli) = await NewAccountAsync();
        using (cli)
        {
            var spaceId = await FirstSpaceIdAsync(client);
            var folder = MakeSkillFolder(("SKILL.md", SkillText));
            try
            {
                Assert.Equal(0, await SkillsCommand.RunAsync(cli, folder, null, null, new StringWriter(), new StringWriter(), TestContext.Current.CancellationToken));
                var errors = new StringWriter();
                var code = await SkillsCommand.RunAsync(cli, folder, null, null, new StringWriter(), errors, TestContext.Current.CancellationToken);

                Assert.Equal(1, code);
                Assert.Contains("greeter", errors.ToString(), StringComparison.Ordinal);
                Assert.Contains("exists already", errors.ToString(), StringComparison.Ordinal);
                Assert.Single((await client.GetTokenAsync($"/api/spaces/{spaceId}/skills")).Items());
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    [Fact]
    public async Task A_bot_name_finds_the_bot_in_all_spaces()
    {
        var (client, cli) = await NewAccountAsync();
        using (cli)
        {
            var spaceId = await FirstSpaceIdAsync(client);
            var botId = await CreateBotAsync(client, spaceId);
            var created = await client.PostJsonAsync("/api/spaces", new { name = "Team" });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var folder = MakeSkillFolder(("SKILL.md", SkillText));
            try
            {
                var code = await SkillsCommand.RunAsync(cli, folder, "Helper", null, new StringWriter(), new StringWriter(), TestContext.Current.CancellationToken);

                Assert.Equal(0, code);
                var skills = (await client.GetTokenAsync($"/api/spaces/{spaceId}/skills")).Items().Single();
                Assert.Equal([botId], skills.Prop("botIds").Items().Select(i => i.Str()));
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    [Fact]
    public async Task An_http_server_with_a_header_from_a_variable_is_added_attached_and_tested()
    {
        await using var server = await McpTestServer.StartAsync();
        var (client, cli) = await NewAccountAsync();
        using (cli)
        {
            var spaceId = await FirstSpaceIdAsync(client);
            var botId = await CreateBotAsync(client, spaceId);
            Environment.SetEnvironmentVariable("CLI_TEST_TOKEN", "cli-secret-123");
            try
            {
                var output = new StringWriter();
                var errors = new StringWriter();
                var code = await McpCommand.RunAsync(cli, "Demo", server.Url, null, [], ["Authorization=Bearer CLI_TEST_TOKEN"], [], "Helper", null, output, errors, TestContext.Current.CancellationToken);

                Assert.Equal(0, code);
                Assert.Contains("echo", output.ToString(), StringComparison.Ordinal);
                Assert.Contains("boom", output.ToString(), StringComparison.Ordinal);
                Assert.DoesNotContain("cli-secret-123", output.ToString(), StringComparison.Ordinal);
                Assert.DoesNotContain("cli-secret-123", errors.ToString(), StringComparison.Ordinal);
                Assert.Contains("Bearer cli-secret-123", server.Authorizations);
                var integrations = (await client.GetTokenAsync($"/api/spaces/{spaceId}/integrations")).Items().Single();
                Assert.Equal([botId], integrations.Prop("botIds").Items().Select(i => i.Str()));
            }
            finally
            {
                Environment.SetEnvironmentVariable("CLI_TEST_TOKEN", null);
            }
        }
    }

    [Fact]
    public async Task A_missing_variable_gives_an_error_with_its_name_and_adds_nothing()
    {
        var (client, cli) = await NewAccountAsync();
        using (cli)
        {
            var spaceId = await FirstSpaceIdAsync(client);
            Environment.SetEnvironmentVariable("CLI_TEST_MISSING", null);
            var error = await Assert.ThrowsAsync<CliException>(() =>
                McpCommand.RunAsync(cli, "Demo", "https://example.com/mcp", null, [], ["Authorization=Bearer CLI_TEST_MISSING"], [], null, null, new StringWriter(), new StringWriter(), TestContext.Current.CancellationToken));

            Assert.Contains("CLI_TEST_MISSING", error.Message, StringComparison.Ordinal);
            Assert.Empty((await client.GetTokenAsync($"/api/spaces/{spaceId}/integrations")).Items());
        }
    }

    [Fact]
    public async Task Both_url_and_command_give_an_error_and_add_nothing()
    {
        var (client, cli) = await NewAccountAsync();
        using (cli)
        {
            var spaceId = await FirstSpaceIdAsync(client);
            var error = await Assert.ThrowsAsync<CliException>(() =>
                McpCommand.RunAsync(cli, "Demo", "https://example.com/mcp", "python3", [], [], [], null, null, new StringWriter(), new StringWriter(), TestContext.Current.CancellationToken));

            Assert.Contains("--url", error.Message, StringComparison.Ordinal);
            Assert.Contains("--command", error.Message, StringComparison.Ordinal);
            Assert.Empty((await client.GetTokenAsync($"/api/spaces/{spaceId}/integrations")).Items());
        }
    }

    [Fact]
    public async Task A_computer_server_with_arguments_is_attached_and_tested()
    {
        var (client, cli) = await NewAccountAsync();
        using (cli)
        {
            var spaceId = await FirstSpaceIdAsync(client);
            await CreateBotAsync(client, spaceId, usesComputer: true);
            api.Sandbox.Reset();
            api.Sandbox.McpTools = new JsonArray
            {
                new JsonObject
                {
                    ["name"] = "echo",
                    ["description"] = "Echoes text.",
                    ["inputSchema"] = JsonNode.Parse("""{"type":"object","properties":{"text":{"type":"string"}}}"""),
                },
            };
            try
            {
                var output = new StringWriter();
                var code = await McpCommand.RunAsync(cli, "Local Helper", null, "python3", ["-m", "helper"], [], [], "Helper", null, output, new StringWriter(), TestContext.Current.CancellationToken);

                Assert.Equal(0, code);
                Assert.Contains("echo", output.ToString(), StringComparison.Ordinal);
                var request = Assert.Single(api.Sandbox.McpRequests);
                Assert.Equal("python3", request["command"]!.GetValue<string>());
                Assert.Equal(["-m", "helper"], request["args"]!.AsArray().Select(item => item!.GetValue<string>()));
                var integrations = (await client.GetTokenAsync($"/api/spaces/{spaceId}/integrations")).Items().Single();
                Assert.Equal("computer", integrations.Prop("transport").Str());
                Assert.Equal("python3", integrations.Prop("command").Str());
            }
            finally
            {
                api.Sandbox.Reset();
            }
        }
    }

    [Fact]
    public async Task A_server_that_needs_a_sign_in_prints_the_page_to_open()
    {
        await using var server = await McpTestServer.StartAsync(requireOAuth: true);
        var (client, cli) = await NewAccountAsync();
        using (cli)
        {
            var spaceId = await FirstSpaceIdAsync(client);
            await CreateBotAsync(client, spaceId);
            var output = new StringWriter();
            var code = await McpCommand.RunAsync(cli, "Secure", server.Url, null, [], [], [], "Helper", null, output, new StringWriter(), TestContext.Current.CancellationToken);

            Assert.Equal(0, code);
            Assert.Contains($"{cli.Server}/integrations/", output.ToString(), StringComparison.Ordinal);
            Assert.Single((await client.GetTokenAsync($"/api/spaces/{spaceId}/integrations")).Items());
        }
    }

    [Fact]
    public async Task A_failed_test_keeps_the_integration_and_gives_exit_code_1()
    {
        var (client, cli) = await NewAccountAsync();
        using (cli)
        {
            var spaceId = await FirstSpaceIdAsync(client);
            var errors = new StringWriter();
            var code = await McpCommand.RunAsync(cli, "Down", "http://127.0.0.1:9/mcp", null, [], [], [], null, null, new StringWriter(), errors, TestContext.Current.CancellationToken);

            Assert.Equal(1, code);
            Assert.Contains("The integration stays.", errors.ToString(), StringComparison.Ordinal);
            Assert.Single((await client.GetTokenAsync($"/api/spaces/{spaceId}/integrations")).Items());
        }
    }

    [Fact]
    public async Task Without_a_bot_and_without_a_space_the_error_names_the_spaces()
    {
        var (client, cli) = await NewAccountAsync();
        using (cli)
        {
            var first = (await client.GetTokenAsync("/api/spaces")).Items().First().Prop("name").Str()!;
            var created = await client.PostJsonAsync("/api/spaces", new { name = "Team" });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);

            var error = await Assert.ThrowsAsync<CliException>(() =>
                McpCommand.RunAsync(cli, "Demo", "https://example.com/mcp", null, [], [], [], null, null, new StringWriter(), new StringWriter(), TestContext.Current.CancellationToken));

            Assert.Contains(first, error.Message, StringComparison.Ordinal);
            Assert.Contains("Team", error.Message, StringComparison.Ordinal);
        }
    }
}
