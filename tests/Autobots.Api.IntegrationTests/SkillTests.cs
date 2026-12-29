using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Autobots.Agent;
using Autobots.Agent.Integrations;
using Autobots.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;

namespace Autobots.Api.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public sealed class SkillTests(ApiFixture api)
{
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

    private static byte[] SkillZip() => MakeZip(
        ("greet/SKILL.md", "---\nname: greeter\ndescription: \"Says hello.\"\n---\nSay hello to the person.\n"),
        ("greet/notes.md", "Notes."),
        ("greet/run.sh", "#!/bin/sh\necho hi\n"));

    private static async Task<(string SpaceId, string BotId)> NewBotAsync(HttpClient client, bool usesComputer = false)
    {
        var spaceId = (await client.GetTokenAsync("/api/spaces")).Items().First().Prop("id").Str()!;
        return await CreateBotAsync(client, spaceId, usesComputer);
    }

    private static async Task<(string SpaceId, string BotId)> CreateBotAsync(HttpClient client, string spaceId, bool usesComputer = false)
    {
        var bot = await client.PostJsonAsync($"/api/spaces/{spaceId}/bots", new { name = "Helper", instructions = "Be brief.", color = "blue", usesComputer });
        Assert.Equal(HttpStatusCode.Created, bot.StatusCode);
        var botId = (await bot.Content.ReadTokenAsync()).Prop("id").Str()!;
        return (spaceId, botId);
    }

    private async Task StartComputerAsync(HttpClient client, string spaceId, string botId)
    {
        var thread = await client.PostJsonAsync($"/api/spaces/{spaceId}/threads", new { botId });
        var threadId = Guid.Parse((await thread.Content.ReadTokenAsync()).Prop("id").Str()!);
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index == 0
            ? FakeModel.ToolCall("shell", new() { ["command"] = "echo hi" })
            : FakeModel.Text("Ok.");
        var response = await client.PostJsonAsync($"/api/spaces/{spaceId}/threads/{threadId}/messages", new { text = "Run it." });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        await api.Services.GetRequiredService<RunHost>().WhenIdleAsync();
    }

    private static async Task<HttpResponseMessage> UploadZipAsync(HttpClient client, string spaceId, byte[] zip, string? botId = null)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(zip);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        form.Add(file, "file", "skill.zip");
        var url = $"/api/spaces/{spaceId}/skills/package" + (botId is null ? "" : $"?botId={botId}");
        return await client.PostAsync(url, form);
    }

    /// <summary>A fake GitHub server for the repository acme/kit that serves the given files.</summary>
    private static async Task<WebApplication> StartFakeGitHubAsync(params (string Path, string Content)[] files)
    {
        const string sha = "0123456789abcdef0123456789abcdef01234567";
        const string tree = "89abcdef0123456789abcdef0123456789abcdef";
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        app.MapGet("/repos/acme/kit/commits", () => Results.Json(new[] { new { sha, commit = new { tree = new { sha = tree } } } }));
        app.MapGet($"/repos/acme/kit/git/trees/{tree}", () => Results.Json(new
        {
            truncated = false,
            tree = files.Select(f => (object)new { path = f.Path, type = "blob", mode = "100644", size = Encoding.UTF8.GetByteCount(f.Content) }).ToArray(),
        }));
        foreach (var (path, content) in files)
        {
            app.MapGet($"/acme/kit/{sha}/{path}", () => Results.Text(content));
        }

        await app.StartAsync();
        return app;
    }

    [Fact]
    public async Task A_zip_upload_with_a_bot_attaches_the_skill_and_a_running_computer_gets_it_without_a_tool_call()
    {
        api.Sandbox.Reset();
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var (spaceId, botId) = await NewBotAsync(client, usesComputer: true);
        await StartComputerAsync(client, spaceId, botId);

        var response = await UploadZipAsync(client, spaceId, SkillZip(), botId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadTokenAsync();
        Assert.Equal(["greeter"], result.Prop("added").Items().Select(i => i.Str()));
        Assert.Empty(result.Prop("skipped").Items());
        Assert.Equal("greeter", Assert.Single(api.Sandbox.SetupSkills).Key);
        var skill = (await client.GetTokenAsync($"/api/spaces/{spaceId}/skills")).Items().Single();
        Assert.Equal(["notes.md", "run.sh"], skill.Prop("files").Items().Select(i => i.Str()));
        Assert.Equal([botId], skill.Prop("botIds").Items().Select(i => i.Str()));
    }

    [Fact]
    public async Task Deleting_a_skill_removes_it_from_all_bots_and_the_running_computer()
    {
        api.Sandbox.Reset();
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var (spaceId, firstBot) = await NewBotAsync(client, usesComputer: true);
        var (_, secondBot) = await CreateBotAsync(client, spaceId);
        await StartComputerAsync(client, spaceId, firstBot);
        Assert.Equal(HttpStatusCode.OK, (await UploadZipAsync(client, spaceId, SkillZip(), firstBot)).StatusCode);
        var skill = (await client.GetTokenAsync($"/api/spaces/{spaceId}/skills")).Items().Single();
        var skillId = skill.Prop("id").Str()!;
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync($"/api/spaces/{spaceId}/bots/{secondBot}/skills/{skillId}", null)).StatusCode);
        Assert.Contains("greeter", api.Sandbox.SetupSkills.Keys);

        var deleted = await client.DeleteAsync($"/api/spaces/{spaceId}/skills/{skillId}");

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty((await client.GetTokenAsync($"/api/spaces/{spaceId}/skills")).Items());
        Assert.Empty(api.Sandbox.SetupSkills);
    }

    [Fact]
    public async Task A_second_upload_of_the_same_zip_is_skipped_and_the_first_skill_stays()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var (spaceId, botId) = await NewBotAsync(client);

        var first = await UploadZipAsync(client, spaceId, SkillZip(), botId);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var second = await UploadZipAsync(client, spaceId, SkillZip(), botId);

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var result = await second.Content.ReadTokenAsync();
        Assert.Empty(result.Prop("added").Items());
        Assert.Contains("greeter", Assert.Single(result.Prop("skipped").Items()).Str(), StringComparison.Ordinal);
        var skill = (await client.GetTokenAsync($"/api/spaces/{spaceId}/skills")).Items().Single();
        Assert.Equal([botId], skill.Prop("botIds").Items().Select(i => i.Str()));
    }

    [Fact]
    public async Task A_zip_without_a_skill_file_is_refused_and_an_upload_without_a_file_is_refused()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var (spaceId, _) = await NewBotAsync(client);

        var noSkill = await UploadZipAsync(client, spaceId, MakeZip(("readme.md", "hello")));
        Assert.Equal(HttpStatusCode.BadRequest, noSkill.StatusCode);
        Assert.Contains("There is no SKILL.md", await noSkill.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        using var empty = new MultipartFormDataContent();
        empty.Add(new StringContent(""), "note");
        var noFile = await client.PostAsync($"/api/spaces/{spaceId}/skills/package", empty);
        Assert.Equal(HttpStatusCode.BadRequest, noFile.StatusCode);
        Assert.Contains("Choose a zip file.", await noFile.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Empty((await client.GetTokenAsync($"/api/spaces/{spaceId}/skills")).Items());
    }

    [Fact]
    public async Task A_member_imports_skills_from_github_and_attaches_them()
    {
        await using var github = await StartFakeGitHubAsync(
            ("skills/greet/SKILL.md", "---\nname: greeter\ndescription: \"Says hello.\"\n---\nSay hello to the person.\n"),
            ("skills/greet/notes.md", "Notes."),
            ("skills/greet/run.sh", "#!/bin/sh\necho hi\n"));
        var address = github.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        var options = api.Services.GetRequiredService<GitHubImportOptions>();
        (options.ApiUrl, options.RawUrl) = (address, address);
        try
        {
            var (owner, _, _) = await TestAccounts.SignUpAsync(api);
            var (member, memberEmail, _) = await TestAccounts.SignUpAsync(api);
            var space = await (await owner.PostJsonAsync("/api/spaces", new { name = "Team" })).Content.ReadTokenAsync();
            var spaceId = space.Prop("id").Str()!;
            var invited = await owner.PostJsonAsync($"/api/spaces/{spaceId}/members", new { email = memberEmail, role = "member" });
            Assert.Equal(HttpStatusCode.Created, invited.StatusCode);
            var (_, botId) = await CreateBotAsync(member, spaceId);

            var response = await member.PostJsonAsync($"/api/spaces/{spaceId}/skills/github", new { source = "acme/kit", botId });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var result = await response.Content.ReadTokenAsync();
            Assert.Equal(["greeter"], result.Prop("added").Items().Select(i => i.Str()));
            Assert.Empty(result.Prop("skipped").Items());
            var skill = (await member.GetTokenAsync($"/api/spaces/{spaceId}/skills")).Items().Single();
            Assert.Equal(["notes.md", "run.sh"], skill.Prop("files").Items().Select(i => i.Str()));
            Assert.Equal([botId], skill.Prop("botIds").Items().Select(i => i.Str()));
        }
        finally
        {
            (options.ApiUrl, options.RawUrl) = (new GitHubImportOptions().ApiUrl, new GitHubImportOptions().RawUrl);
        }
    }

    [Fact]
    public async Task A_skill_file_in_the_root_of_the_source_makes_one_skill_with_all_of_its_files()
    {
        await using var github = await StartFakeGitHubAsync(
            ("SKILL.md", "---\nname: kit\ndescription: \"The kit.\"\n---\nKit instructions.\n"),
            ("run.sh", "#!/bin/sh\necho hi\n"),
            (".github/workflows/ci.yml", "name: ci\n"),
            ("skills/other/SKILL.md", "---\nname: other\ndescription: \"Other.\"\n---\nOther instructions.\n"));
        var address = github.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        var options = api.Services.GetRequiredService<GitHubImportOptions>();
        (options.ApiUrl, options.RawUrl) = (address, address);
        try
        {
            var (client, _, _) = await TestAccounts.SignUpAsync(api);
            var spaceId = (await client.GetTokenAsync("/api/spaces")).Items().First().Prop("id").Str()!;

            var response = await client.PostJsonAsync($"/api/spaces/{spaceId}/skills/github", new { source = "acme/kit" });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var result = await response.Content.ReadTokenAsync();
            Assert.Equal(["kit"], result.Prop("added").Items().Select(i => i.Str()));
            Assert.Empty(result.Prop("skipped").Items());
            var skill = (await client.GetTokenAsync($"/api/spaces/{spaceId}/skills")).Items().Single();
            Assert.Equal(["run.sh", "skills/other/SKILL.md"], skill.Prop("files").Items().Select(i => i.Str()));
        }
        finally
        {
            (options.ApiUrl, options.RawUrl) = (new GitHubImportOptions().ApiUrl, new GitHubImportOptions().RawUrl);
        }
    }

    [Fact]
    public async Task A_bot_of_another_space_is_not_found_and_adds_nothing()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var (stranger, _, _) = await TestAccounts.SignUpAsync(api);
        var (spaceId, _) = await NewBotAsync(client);
        var (_, otherBotId) = await NewBotAsync(stranger);

        var response = await UploadZipAsync(client, spaceId, SkillZip(), otherBotId);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty((await client.GetTokenAsync($"/api/spaces/{spaceId}/skills")).Items());
    }
}
