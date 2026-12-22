using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Autobots.Agent;
using Autobots.Agent.Integrations;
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
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Autobots.Api.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public sealed class InstallSkillTests(ApiFixture api)
{
    private sealed record Chat(HttpClient Client, string SpaceId, string BotId, Guid ThreadId, Guid AccountId);

    private async Task<Chat> NewChatAsync(bool usesComputer = false)
    {
        api.Sandbox.Reset();
        var (client, _, accountId) = await TestAccounts.SignUpAsync(api);
        var spaceId = (await client.GetTokenAsync("/api/spaces")).Items().First().Prop("id").Str()!;
        var bot = await client.PostJsonAsync($"/api/spaces/{spaceId}/bots", new { name = "Helper", instructions = "Be brief.", color = "blue", usesComputer });
        Assert.Equal(HttpStatusCode.Created, bot.StatusCode);
        var botId = (await bot.Content.ReadTokenAsync()).Prop("id").Str()!;
        var thread = await client.PostJsonAsync($"/api/spaces/{spaceId}/threads", new { botId });
        return new Chat(client, spaceId, botId, Guid.Parse((await thread.Content.ReadTokenAsync()).Prop("id").Str()!), Guid.Parse(accountId));
    }

    private async Task SendAndWaitAsync(Chat chat, string text)
    {
        var response = await chat.Client.PostJsonAsync($"/api/spaces/{chat.SpaceId}/threads/{chat.ThreadId}/messages", new { text });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        await api.Services.GetRequiredService<RunHost>().WhenIdleAsync();
    }

    private async Task SendWithAttachmentAsync(Chat chat, string attachmentId)
    {
        var response = await chat.Client.PostJsonAsync($"/api/spaces/{chat.SpaceId}/threads/{chat.ThreadId}/messages", new { text = "Install it.", attachmentIds = new[] { attachmentId } });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        await api.Services.GetRequiredService<RunHost>().WhenIdleAsync();
    }

    private static async Task<List<JToken>> CallsAsync(Chat chat) =>
        [.. (await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/threads/{chat.ThreadId}/messages"))
            .Items().SelectMany(m => m.Prop("blocks").Items()).Where(b => b.Prop("type").Str() == "tool_call")];

    private async Task DecideAsync(Chat chat, JToken call, string decision)
    {
        var response = await chat.Client.PostAsync($"/api/spaces/{chat.SpaceId}/approvals/{call.Prop("approvalId").Str()}/{decision}", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await api.Services.GetRequiredService<RunHost>().WhenIdleAsync();
    }

    private static async Task<string> UploadAttachmentAsync(HttpClient client, string spaceId, string fileName, byte[] bytes, string contentType)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(file, "file", fileName);
        var response = await client.PostAsync($"/api/spaces/{spaceId}/attachments", form);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadTokenAsync()).Prop("id").Str()!;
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

    private static byte[] SkillZip() => MakeZip(
        ("greet/SKILL.md", "---\nname: greeter\ndescription: \"Says hello.\"\n---\nSay hello to the person.\n"),
        ("greet/notes.md", "Notes."));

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

    private static async Task<HttpResponseMessage> UploadZipToLibraryAsync(HttpClient client, string spaceId, byte[] zip, string? botId = null)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(zip);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        form.Add(file, "file", "skill.zip");
        var url = $"/api/spaces/{spaceId}/skills/package" + (botId is null ? "" : $"?botId={botId}");
        return await client.PostAsync(url, form);
    }

    [Fact]
    public async Task A_zip_from_the_chat_installs_after_the_approval_and_load_skill_works_in_the_same_run()
    {
        var chat = await NewChatAsync();
        var attachmentId = await UploadAttachmentAsync(chat.Client, chat.SpaceId, "skill.zip", SkillZip(), "application/zip");
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index switch
        {
            0 => FakeModel.ToolCall("install_skill", new() { ["chat_file"] = "skill.zip" }),
            1 => FakeModel.ToolCall("load_skill", new() { ["name"] = "greeter" }, "call-2"),
            _ => FakeModel.Text($"Loaded: {ToolTests.ResultOf(call)}"),
        };

        await SendWithAttachmentAsync(chat, attachmentId);
        Assert.Equal("awaiting", Assert.Single(await CallsAsync(chat)).Prop("status").Str());
        await DecideAsync(chat, (await CallsAsync(chat)).Single(), "approve");

        var calls = await CallsAsync(chat);
        Assert.Equal(["done", "done"], calls.Select(c => c.Prop("status").Str()));
        Assert.Contains("greeter", calls[0].Prop("result").Str(), StringComparison.Ordinal);
        Assert.Contains("load_skill", calls[0].Prop("result").Str(), StringComparison.Ordinal);
        Assert.DoesNotContain("coding CLIs", calls[0].Prop("result").Str(), StringComparison.Ordinal);
        Assert.Contains("Say hello to the person.", calls[1].Prop("result").Str(), StringComparison.Ordinal);
        var skill = (await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/skills")).Items().Single();
        Assert.Equal([chat.BotId], skill.Prop("botIds").Items().Select(i => i.Str()));
    }

    [Fact]
    public async Task A_denied_approval_installs_nothing()
    {
        var chat = await NewChatAsync();
        var attachmentId = await UploadAttachmentAsync(chat.Client, chat.SpaceId, "skill.zip", SkillZip(), "application/zip");
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index == 0
            ? FakeModel.ToolCall("install_skill", new() { ["chat_file"] = "skill.zip" })
            : FakeModel.Text("Did not install.");

        await SendWithAttachmentAsync(chat, attachmentId);
        await DecideAsync(chat, (await CallsAsync(chat)).Single(), "deny");

        Assert.Equal("denied", Assert.Single(await CallsAsync(chat)).Prop("status").Str());
        Assert.Empty((await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/skills")).Items());
    }

    [Fact]
    public async Task A_file_of_another_thread_is_not_found()
    {
        var chat = await NewChatAsync();
        var attachmentId = await UploadAttachmentAsync(chat.Client, chat.SpaceId, "skill.zip", SkillZip(), "application/zip");
        api.Model.Use(_ => FakeModel.Tokens("Ok."));
        await SendWithAttachmentAsync(chat, attachmentId);

        var otherThread = await chat.Client.PostJsonAsync($"/api/spaces/{chat.SpaceId}/threads", new { botId = chat.BotId });
        var other = chat with { ThreadId = Guid.Parse((await otherThread.Content.ReadTokenAsync()).Prop("id").Str()!) };
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index == 0
            ? FakeModel.ToolCall("install_skill", new() { ["chat_file"] = "skill.zip" })
            : FakeModel.Text($"Result: {ToolTests.ResultOf(call)}");

        await SendAndWaitAsync(other, "Install it.");
        await DecideAsync(other, (await CallsAsync(other)).Single(), "approve");

        var call = Assert.Single(await CallsAsync(other));
        Assert.Equal("error", call.Prop("status").Str());
        Assert.Contains("This chat has no file with the name skill.zip.", call.Prop("result").Str(), StringComparison.Ordinal);
        Assert.Empty((await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/skills")).Items());
    }

    [Fact]
    public async Task A_zip_with_a_parent_folder_entry_gives_the_path_error()
    {
        var chat = await NewChatAsync();
        var zip = MakeZip(("../evil/SKILL.md", "---\nname: evil\ndescription: \"Evil.\"\n---\nDo it.\n"));
        var attachmentId = await UploadAttachmentAsync(chat.Client, chat.SpaceId, "evil.zip", zip, "application/zip");
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index == 0
            ? FakeModel.ToolCall("install_skill", new() { ["chat_file"] = "evil.zip" })
            : FakeModel.Text($"Result: {ToolTests.ResultOf(call)}");

        await SendWithAttachmentAsync(chat, attachmentId);
        await DecideAsync(chat, (await CallsAsync(chat)).Single(), "approve");

        var call = Assert.Single(await CallsAsync(chat));
        Assert.Equal("error", call.Prop("status").Str());
        Assert.Contains("A file path of a package is not valid.", call.Prop("result").Str(), StringComparison.Ordinal);
        Assert.Empty((await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/skills")).Items());
    }

    [Fact]
    public async Task A_single_skill_file_from_the_chat_installs()
    {
        var chat = await NewChatAsync();
        var content = Encoding.UTF8.GetBytes("---\nname: single-skill\ndescription: \"One file.\"\n---\nSingle instructions.\n");
        var attachmentId = await UploadAttachmentAsync(chat.Client, chat.SpaceId, "SKILL.md", content, "text/markdown");
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index == 0
            ? FakeModel.ToolCall("install_skill", new() { ["chat_file"] = "SKILL.md" })
            : FakeModel.Text($"Result: {ToolTests.ResultOf(call)}");

        await SendWithAttachmentAsync(chat, attachmentId);
        await DecideAsync(chat, (await CallsAsync(chat)).Single(), "approve");

        Assert.Equal("done", Assert.Single(await CallsAsync(chat)).Prop("status").Str());
        var skill = (await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/skills")).Items().Single();
        Assert.Equal("single-skill", skill.Prop("name").Str());
        Assert.Equal([chat.BotId], skill.Prop("botIds").Items().Select(i => i.Str()));
    }

    [Fact]
    public async Task A_library_skill_is_attached_to_the_bot()
    {
        var chat = await NewChatAsync();
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
            db.Skills.Add(new Skill { SpaceId = Guid.Parse(chat.SpaceId), Name = "greeter", Description = "Says hello.", Instructions = "Say hello.", Files = new JArray() });
            await db.SaveChangesAsync();
        }

        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index == 0
            ? FakeModel.ToolCall("install_skill", new() { ["library_name"] = "greeter" })
            : FakeModel.Text($"Result: {ToolTests.ResultOf(call)}");

        await SendAndWaitAsync(chat, "Install greeter.");
        await DecideAsync(chat, (await CallsAsync(chat)).Single(), "approve");

        var call = Assert.Single(await CallsAsync(chat));
        Assert.Equal("done", call.Prop("status").Str());
        Assert.Contains("greeter", call.Prop("result").Str(), StringComparison.Ordinal);
        var skill = (await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/skills")).Items().Single();
        Assert.Equal([chat.BotId], skill.Prop("botIds").Items().Select(i => i.Str()));
    }

    [Fact]
    public async Task A_github_source_installs_and_attaches_the_skill()
    {
        await using var github = await StartFakeGitHubAsync(
            ("skills/greet/SKILL.md", "---\nname: greeter\ndescription: \"Says hello.\"\n---\nSay hello to the person.\n"),
            ("skills/greet/notes.md", "Notes."));
        var address = github.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        var options = api.Services.GetRequiredService<GitHubImportOptions>();
        (options.ApiUrl, options.RawUrl) = (address, address);
        try
        {
            var chat = await NewChatAsync();
            api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index == 0
                ? FakeModel.ToolCall("install_skill", new() { ["github"] = "acme/kit" })
                : FakeModel.Text($"Result: {ToolTests.ResultOf(call)}");

            await SendAndWaitAsync(chat, "Install it.");
            await DecideAsync(chat, (await CallsAsync(chat)).Single(), "approve");

            var call = Assert.Single(await CallsAsync(chat));
            Assert.Equal("done", call.Prop("status").Str());
            Assert.Contains("greeter", call.Prop("result").Str(), StringComparison.Ordinal);
            var skill = (await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/skills")).Items().Single();
            Assert.Equal([chat.BotId], skill.Prop("botIds").Items().Select(i => i.Str()));
        }
        finally
        {
            (options.ApiUrl, options.RawUrl) = (new GitHubImportOptions().ApiUrl, new GitHubImportOptions().RawUrl);
        }
    }

    [Fact]
    public async Task A_folder_of_the_computer_installs_and_load_skill_works()
    {
        var chat = await NewChatAsync(usesComputer: true);
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index switch
        {
            0 => FakeModel.ToolCall("write_file", new() { ["path"] = "myskill/SKILL.md", ["content"] = "---\nname: folder-skill\ndescription: \"From a folder.\"\n---\nFolder instructions.\n" }),
            1 => FakeModel.ToolCall("write_file", new() { ["path"] = "myskill/notes.md", ["content"] = "Notes." }, "call-2"),
            2 => FakeModel.ToolCall("install_skill", new() { ["computer_folder"] = "myskill" }, "call-3"),
            3 => FakeModel.ToolCall("load_skill", new() { ["name"] = "folder-skill" }, "call-4"),
            _ => FakeModel.Text($"Loaded: {ToolTests.ResultOf(call)}"),
        };

        await SendAndWaitAsync(chat, "Write a skill and install it.");
        var calls = await CallsAsync(chat);
        Assert.Equal(["done", "done", "awaiting"], calls.Select(c => c.Prop("status").Str()));
        await DecideAsync(chat, calls[2], "approve");

        calls = await CallsAsync(chat);
        Assert.Equal(["done", "done", "done", "done"], calls.Select(c => c.Prop("status").Str()));
        Assert.Contains("folder-skill", calls[2].Prop("result").Str(), StringComparison.Ordinal);
        Assert.Contains("load_skill", calls[2].Prop("result").Str(), StringComparison.Ordinal);
        Assert.Contains("coding CLIs on the computer", calls[2].Prop("result").Str(), StringComparison.Ordinal);
        Assert.Contains("Folder instructions.", calls[3].Prop("result").Str(), StringComparison.Ordinal);
        var pack = Assert.Single(api.Sandbox.Commands, c => c.Count >= 4 && c[0] == "python3" && c[1] == "-I" && c[2] == "-c" && c[3].Contains("zipfile.ZipFile", StringComparison.Ordinal));
        Assert.Equal("./myskill", pack[4]);
        Assert.DoesNotContain("myskill", pack[3], StringComparison.Ordinal);
        var skill = (await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/skills")).Items().Single();
        Assert.Equal("folder-skill", skill.Prop("name").Str());
        Assert.Equal([chat.BotId], skill.Prop("botIds").Items().Select(i => i.Str()));
    }

    [Fact]
    public async Task A_bot_without_a_computer_gets_an_error_for_computer_folder()
    {
        var chat = await NewChatAsync(usesComputer: false);
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index == 0
            ? FakeModel.ToolCall("install_skill", new() { ["computer_folder"] = "myskill" })
            : FakeModel.Text($"Result: {ToolTests.ResultOf(call)}");

        await SendAndWaitAsync(chat, "Install the folder.");
        await DecideAsync(chat, (await CallsAsync(chat)).Single(), "approve");

        var call = Assert.Single(await CallsAsync(chat));
        Assert.Equal("error", call.Prop("status").Str());
        Assert.Contains("This bot has no computer.", call.Prop("result").Str(), StringComparison.Ordinal);
        Assert.Empty(api.Sandbox.Ensured);
    }

    [Fact]
    public async Task A_name_that_exists_gives_the_bot_text_and_a_hint_to_use_library_name()
    {
        var chat = await NewChatAsync();
        var first = await UploadZipToLibraryAsync(chat.Client, chat.SpaceId, SkillZip(), chat.BotId);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var attachmentId = await UploadAttachmentAsync(chat.Client, chat.SpaceId, "skill.zip", SkillZip(), "application/zip");
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index == 0
            ? FakeModel.ToolCall("install_skill", new() { ["chat_file"] = "skill.zip" })
            : FakeModel.Text($"Result: {ToolTests.ResultOf(call)}");

        await SendWithAttachmentAsync(chat, attachmentId);
        await DecideAsync(chat, (await CallsAsync(chat)).Single(), "approve");

        var call = Assert.Single(await CallsAsync(chat));
        Assert.Equal("done", call.Prop("status").Str());
        Assert.Contains("The skill greeter is in the library already. Turn it on for this bot, or delete it first to replace it.", call.Prop("result").Str(), StringComparison.Ordinal);
        Assert.Contains("Use library_name", call.Prop("result").Str(), StringComparison.Ordinal);
        Assert.Single((await chat.Client.GetTokenAsync($"/api/spaces/{chat.SpaceId}/skills")).Items());
    }

    [Fact]
    public async Task An_account_that_is_not_a_member_is_refused()
    {
        var chat = await NewChatAsync();
        var (_, _, strangerId) = await TestAccounts.SignUpAsync(api);
        await using var scope = api.Services.CreateAsyncScope();
        var tool = scope.ServiceProvider.GetServices<ITool>().Single(t => t.Definition.Name == "install_skill");
        var context = new ToolContext(scope.ServiceProvider, Guid.Parse(chat.SpaceId), Guid.Parse(chat.BotId), chat.ThreadId, Guid.Parse(strangerId));

        var refusal = await Assert.ThrowsAsync<ToolInputException>(() => tool.RunAsync(new JObject { ["library_name"] = "greeter" }, context, CancellationToken.None));

        Assert.Equal("Only a member of the space can install a skill.", refusal.Message);
    }

    [Fact]
    public async Task More_than_one_source_names_the_four_sources()
    {
        var chat = await NewChatAsync();
        await using var scope = api.Services.CreateAsyncScope();
        var tool = scope.ServiceProvider.GetServices<ITool>().Single(t => t.Definition.Name == "install_skill");
        var context = new ToolContext(scope.ServiceProvider, Guid.Parse(chat.SpaceId), Guid.Parse(chat.BotId), chat.ThreadId, chat.AccountId);

        var refusal = await Assert.ThrowsAsync<ToolInputException>(() => tool.RunAsync(new JObject { ["library_name"] = "greeter", ["github"] = "acme/kit" }, context, CancellationToken.None));

        Assert.Equal("Give exactly one of library_name, github, chat_file, or computer_folder.", refusal.Message);
    }

    [Fact]
    public async Task The_approval_row_has_the_exact_source()
    {
        var chat = await NewChatAsync();
        var attachmentId = await UploadAttachmentAsync(chat.Client, chat.SpaceId, "skill.zip", SkillZip(), "application/zip");
        api.Model.Use(_ => FakeModel.Tokens()).UpdateScript = call => call.Index == 0
            ? FakeModel.ToolCall("install_skill", new() { ["chat_file"] = "skill.zip" })
            : FakeModel.Text("Done.");

        await SendWithAttachmentAsync(chat, attachmentId);

        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var approval = await db.Approvals.SingleAsync(a => a.ToolName == "install_skill" && db.Runs.Any(r => r.Id == a.RunId && r.ThreadId == chat.ThreadId));
        Assert.Equal("""{"chat_file":"skill.zip"}""", approval.Arguments.ToString(Formatting.None));
        await DecideAsync(chat, (await CallsAsync(chat)).Single(), "deny");
    }
}
