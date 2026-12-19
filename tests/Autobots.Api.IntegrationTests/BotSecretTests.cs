using System.Net;
using System.Net.Http.Json;
using Autobots.Data.Persistence;
using Autobots.Serialization;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Api.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public sealed class BotSecretTests(ApiFixture api)
{
    private const string PlainValue = "ghp_example_value";

    private static async Task<string> PersonalSpaceAsync(HttpClient client) =>
        (await client.GetTokenAsync("/api/spaces")).Items().First().Prop("id").Str()!;

    private static async Task<string> CreateBotAsync(HttpClient client, string spaceId)
    {
        var response = await client.PostJsonAsync($"/api/spaces/{spaceId}/bots", new { name = "Helper" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadTokenAsync()).Prop("id").Str()!;
    }

    private AutobotsDbContext OpenDb() =>
        new(DatabaseOptions.Configure(new DbContextOptionsBuilder<AutobotsDbContext>(), api.ConnectionString).Options);

    [Fact]
    public async Task A_secret_is_listed_by_name_and_its_value_is_never_returned()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = await PersonalSpaceAsync(client);
        var botId = await CreateBotAsync(client, spaceId);
        var path = $"/api/spaces/{spaceId}/bots/{botId}/secrets";

        var first = await client.PutJsonAsync($"{path}/GITHUB_TOKEN", new { value = PlainValue });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.DoesNotContain(PlainValue, await first.Content.ReadAsStringAsync());

        var second = await client.PutJsonAsync($"{path}/GITHUB_TOKEN", new { value = "ghp_second_value" });
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.DoesNotContain("ghp_second_value", await second.Content.ReadAsStringAsync());

        var listed = await client.GetStringAsync(path);
        Assert.DoesNotContain(PlainValue, listed);
        Assert.DoesNotContain("ghp_second_value", listed);
        var only = Assert.Single(Json.Parse(listed).Items());
        Assert.Equal("GITHUB_TOKEN", only.Prop("name").Str());

        await using var db = OpenDb();
        var stored = (await db.BotSecrets.AsNoTracking().SingleAsync(s => s.BotId == Guid.Parse(botId))).EncryptedValue;
        Assert.DoesNotContain(PlainValue, stored);
        Assert.DoesNotContain("ghp_second_value", stored);
    }

    [Fact]
    public async Task A_bad_secret_name_or_an_empty_value_is_refused()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = await PersonalSpaceAsync(client);
        var botId = await CreateBotAsync(client, spaceId);
        var path = $"/api/spaces/{spaceId}/bots/{botId}/secrets";

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutJsonAsync($"{path}/lower", new { value = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutJsonAsync($"{path}/PATH", new { value = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutJsonAsync($"{path}/GOOD_NAME", new { value = "  " })).StatusCode);
    }

    [Fact]
    public async Task A_removed_secret_is_gone_and_another_space_cannot_see_the_secrets()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = await PersonalSpaceAsync(client);
        var botId = await CreateBotAsync(client, spaceId);
        var path = $"/api/spaces/{spaceId}/bots/{botId}/secrets";

        await client.PutJsonAsync($"{path}/TOKEN", new { value = "abc" });

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{path}/TOKEN")).StatusCode);
        Assert.Empty((await client.GetTokenAsync(path)).Items());
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"{path}/TOKEN")).StatusCode);

        var (stranger, _, _) = await TestAccounts.SignUpAsync(api);
        var refused = await stranger.GetAsync(path);
        Assert.True(refused.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound);
    }
}
