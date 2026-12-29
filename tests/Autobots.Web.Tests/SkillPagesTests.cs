using System.IO.Compression;
using System.Net;
using System.Text.RegularExpressions;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Autobots.Web.Tests;

public sealed partial class SkillPagesTests : IDisposable
{
    private readonly FakeApiClient _api = new()
    {
        Me = new AccountInfo(Guid.NewGuid(), "a@example.com", "Ada"),
        Spaces = [new SpaceInfo(Guid.NewGuid(), "Home", "personal", "owner")],
    };

    private readonly FakeBotApiClient _bots = new();
    private readonly FakeKnowledgeApiClient _knowledge = new();
    private readonly WebApplicationFactory<Program> _factory;
    private readonly Guid _botId = Guid.NewGuid();

    public SkillPagesTests()
    {
        _bots.Bots.Add(new BotInfo(_botId, "Helper", "", "", "blue"));
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.AddShellFakes();
                services.AddScoped<IApiClient>(_ => _api);
                services.AddScoped<IBotApiClient>(_ => _bots);
                services.AddScoped<IKnowledgeApiClient>(_ => _knowledge);
            }));
    }

    public void Dispose() => _factory.Dispose();

    private HttpClient Client() => _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

    private static async Task<string> BodyAsync(HttpResponseMessage response) =>
        await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

    private SkillInfo AddSkill(string name, string description = "", Guid? botId = null)
    {
        var skill = new SkillInfo(Guid.NewGuid(), name, description, "", [], botId is { } id ? [id] : []);
        _knowledge.Skills.Add(skill);
        return skill;
    }

    [Fact]
    public async Task The_settings_page_shows_a_switch_for_each_skill_with_its_state()
    {
        var on = AddSkill("Greeter", "Says hello.", _botId);
        var off = AddSkill("Reporter", "Writes reports.");

        using var response = await Client().GetAsync($"/bots/{_botId}", TestContext.Current.CancellationToken);

        var body = await BodyAsync(response);
        Assert.Contains("Greeter", body, StringComparison.Ordinal);
        Assert.Contains("Says hello.", body, StringComparison.Ordinal);
        Assert.Contains("Writes reports.", body, StringComparison.Ordinal);
        Assert.Contains("name=\"skillsShown\" value=\"true\"", body, StringComparison.Ordinal);
        Assert.Contains($"name=\"skillIds\" value=\"{on.Id}\" checked=\"checked\"", body, StringComparison.Ordinal);
        Assert.Contains($"name=\"skillIds\" value=\"{off.Id}\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain($"value=\"{off.Id}\" checked", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_save_changes_only_the_skill_that_changed()
    {
        var on = AddSkill("Greeter", "", _botId);
        var off = AddSkill("Reporter", "", _botId);

        using var response = await PostFormAsync($"/bots/{_botId}", $"/bots/{_botId}", new()
        {
            ["section"] = "skills",
            ["skillsShown"] = "true",
            ["skillIds"] = on.Id.ToString(),
        });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var change = Assert.Single(_knowledge.Calls);
        Assert.Equal($"detach {off.Id}", change);
        Assert.Contains(_botId, Assert.Single(_knowledge.Skills, s => s.Id == on.Id).BotIds);
        Assert.DoesNotContain(_botId, Assert.Single(_knowledge.Skills, s => s.Id == off.Id).BotIds);
    }

    [Fact]
    public async Task A_folder_upload_reaches_the_api_as_a_zip_with_its_relative_paths()
    {
        using var response = await PostMultipartAsync($"/bots/{_botId}", $"/bots/{_botId}/skills", form =>
        {
            form.Add(new ByteArrayContent("# Skill"u8.ToArray()), "folder", "my-skill/SKILL.md");
            form.Add(new ByteArrayContent("echo hi"u8.ToArray()), "folder", "my-skill/scripts/run.sh");
        });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal($"/bots/{_botId}", response.Headers.Location?.OriginalString);
        var install = Assert.Single(_knowledge.Installed);
        Assert.Equal(_api.Spaces[0].Id, install.SpaceId);
        Assert.Equal(_botId, install.BotId);
        using var archive = new ZipArchive(new MemoryStream(install.Zip));
        Assert.Equal(["my-skill/SKILL.md", "my-skill/scripts/run.sh"], archive.Entries.Select(e => e.FullName).ToArray());
    }

    [Fact]
    public async Task A_zip_file_goes_through_unchanged()
    {
        var zip = SampleZip();
        using var response = await PostMultipartAsync($"/bots/{_botId}", $"/bots/{_botId}/skills", form =>
            form.Add(new ByteArrayContent(zip), "zip", "skills.zip"));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(zip, Assert.Single(_knowledge.Installed).Zip);
    }

    [Fact]
    public async Task A_github_source_reaches_the_api_with_the_bot_id()
    {
        using var response = await PostMultipartAsync($"/bots/{_botId}", $"/bots/{_botId}/skills", form =>
            form.Add(new StringContent("owner/repo"), "source"));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal($"/bots/{_botId}", response.Headers.Location?.OriginalString);
        var install = Assert.Single(_knowledge.GitHubInstalls);
        Assert.Equal(_api.Spaces[0].Id, install.SpaceId);
        Assert.Equal(_botId, install.BotId);
        Assert.Equal("owner/repo", install.Source);
    }

    [Fact]
    public async Task An_api_error_or_a_skipped_skill_shows_on_the_page()
    {
        _knowledge.InstallError = "The zip has no SKILL.md file.";
        using var failed = await PostMultipartAsync($"/bots/{_botId}", $"/bots/{_botId}/skills", SampleZipForm);
        Assert.Equal(HttpStatusCode.OK, failed.StatusCode);
        Assert.Contains("The zip has no SKILL.md file.", await BodyAsync(failed), StringComparison.Ordinal);

        _knowledge.InstallError = null;
        _knowledge.InstallSkipped.Add("The skill greeter was left out. A skill with this name already exists.");
        using var skipped = await PostMultipartAsync($"/bots/{_botId}", $"/bots/{_botId}/skills", SampleZipForm);
        Assert.Equal(HttpStatusCode.OK, skipped.StatusCode);
        Assert.Contains("A skill with this name already exists.", await BodyAsync(skipped), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_page_for_a_new_bot_has_no_skill_block()
    {
        AddSkill("Greeter", "", _botId);

        using var response = await Client().GetAsync("/bots/new", TestContext.Current.CancellationToken);

        var body = await BodyAsync(response);
        Assert.DoesNotContain("skillIds", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Add a skill", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_skill_id_shows_as_text_outside_an_attribute()
    {
        AddSkill("Greeter", "", _botId);
        AddSkill("Reporter");

        using var response = await Client().GetAsync($"/bots/{_botId}", TestContext.Current.CancellationToken);

        var text = TagPattern().Replace(await BodyAsync(response), " ");
        foreach (var skill in _knowledge.Skills)
        {
            Assert.DoesNotContain(skill.Id.ToString(), text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task The_skills_page_offers_the_three_sources_and_the_written_skill()
    {
        using var response = await Client().GetAsync("/skills", TestContext.Current.CancellationToken);

        var body = await BodyAsync(response);
        Assert.Contains("Add a skill", body, StringComparison.Ordinal);
        Assert.Contains("Write a skill", body, StringComparison.Ordinal);
        Assert.DoesNotContain("New skill", body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"files\"", body, StringComparison.Ordinal);
        Assert.Contains("action=\"/skills/install\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Skills_show_searchable_bot_access_and_warn_that_deletion_affects_every_bot()
    {
        var skill = AddSkill("Greeter", "Says hello.", _botId);
        AddSkill("Reporter", "Writes reports.");
        _bots.Bots.Add(new BotInfo(Guid.NewGuid(), "Reporter", "", "", "blue"));

        using var response = await Client().GetAsync("/skills", TestContext.Current.CancellationToken);
        var body = await BodyAsync(response);

        Assert.Equal(3, Regex.Count(body, "<details class=\"settings-card\" name=\"skills-sections\""));
        var installed = Regex.Match(body, "<details class=\"settings-card\" name=\"skills-sections\"[^>]*>[\\s\\S]*?</details>").Value;
        Assert.Contains("<span>Installed skills</span>", installed, StringComparison.Ordinal);
        Assert.Contains("<strong>Greeter</strong>", installed, StringComparison.Ordinal);
        Assert.Contains("<strong>Reporter</strong>", installed, StringComparison.Ordinal);
        Assert.Contains("Bots with access", body, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Search bots for Greeter\"", body, StringComparison.Ordinal);
        Assert.Contains($"action=\"/skills/{skill.Id}/bots/{_botId}\"", body, StringComparison.Ordinal);
        Assert.Contains("name=\"attached\" value=\"true\" checked=\"checked\"", body, StringComparison.Ordinal);
        Assert.Contains("name=\"attached\" value=\"true\" />", body, StringComparison.Ordinal);
        Assert.Contains("This removes the skill from every bot that uses it.", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Save bots", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Changing_one_bot_updates_only_its_access_and_reports_failures()
    {
        var skill = AddSkill("Greeter", "", _botId);
        var otherId = Guid.NewGuid();
        _bots.Bots.Add(new BotInfo(otherId, "Reporter", "", "", "blue"));
        var path = $"/skills/{skill.Id}/bots/{otherId}";

        using var added = await PostFormAsync("/skills", path, new() { ["attached"] = "true" }, ajax: true);
        Assert.Equal(HttpStatusCode.NoContent, added.StatusCode);
        Assert.Contains(_botId, Assert.Single(_knowledge.Skills).BotIds);
        Assert.Contains(otherId, Assert.Single(_knowledge.Skills).BotIds);

        using var removed = await PostFormAsync("/skills", path, [], ajax: true);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Equal([_botId], Assert.Single(_knowledge.Skills).BotIds);

        _knowledge.AttachError = "Could not update access.";
        using var failed = await PostFormAsync("/skills", path, new() { ["attached"] = "true" }, ajax: true);
        Assert.Equal(HttpStatusCode.BadRequest, failed.StatusCode);
        Assert.Contains("Could not update access.", await BodyAsync(failed), StringComparison.Ordinal);
        Assert.Equal([_botId], Assert.Single(_knowledge.Skills).BotIds);
    }

    [Fact]
    public async Task The_skills_page_installs_from_a_github_source_without_a_bot()
    {
        using var response = await PostMultipartAsync("/skills", "/skills/install", form =>
            form.Add(new StringContent("owner/repo"), "source"));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/skills", response.Headers.Location?.OriginalString);
        var install = Assert.Single(_knowledge.GitHubInstalls);
        Assert.Equal(_api.Spaces[0].Id, install.SpaceId);
        Assert.Null(install.BotId);
        Assert.Equal("owner/repo", install.Source);
    }

    private static void SampleZipForm(MultipartFormDataContent form) =>
        form.Add(new ByteArrayContent(SampleZip()), "zip", "skills.zip");

    private static byte[] SampleZip()
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry("my-skill/SKILL.md");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("# Skill");
        }

        return buffer.ToArray();
    }

    private async Task<HttpResponseMessage> PostFormAsync(string tokenPage, string path, Dictionary<string, string> fields, bool ajax = false)
    {
        var client = Client();
        using var page = await client.GetAsync(tokenPage, TestContext.Current.CancellationToken);
        var body = await BodyAsync(page);
        fields["__RequestVerificationToken"] = TokenPattern().Match(body).Groups[1].Value;
        var cookie = Cookie(page);
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(fields) };
        request.Headers.Add("Cookie", cookie);
        if (ajax)
        {
            request.Headers.Add("X-Requested-With", "XMLHttpRequest");
        }

        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private async Task<HttpResponseMessage> PostMultipartAsync(string tokenPage, string path, Action<MultipartFormDataContent> addFields)
    {
        var client = Client();
        using var page = await client.GetAsync(tokenPage, TestContext.Current.CancellationToken);
        var body = await BodyAsync(page);
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(TokenPattern().Match(body).Groups[1].Value), "__RequestVerificationToken");
        addFields(form);
        var cookie = Cookie(page);
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = form };
        request.Headers.Add("Cookie", cookie);
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static string Cookie(HttpResponseMessage page) =>
        page.Headers.GetValues("Set-Cookie").First(c => c.Contains(".AspNetCore.Antiforgery", StringComparison.Ordinal)).Split(';')[0];

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex TagPattern();
}
