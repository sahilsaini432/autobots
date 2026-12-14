using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Autobots.Api.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public sealed class BotTests(ApiFixture api)
{
    private static async Task<string> PersonalSpaceAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/spaces")).EnumerateArray().First().GetProperty("id").GetString()!;

    private static async Task<JsonElement> CreateAsync(HttpClient client, string spaceId, string name)
    {
        var response = await client.PostAsJsonAsync($"/api/spaces/{spaceId}/bots", new { name, instructions = "Be brief.", color = "blue" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task A_created_bot_appears_in_the_list_with_its_settings()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = await PersonalSpaceAsync(client);

        var bot = await CreateAsync(client, spaceId, "  Helper ");

        Assert.Equal("Helper", bot.GetProperty("name").GetString());
        var list = await client.GetFromJsonAsync<JsonElement>($"/api/spaces/{spaceId}/bots");
        var only = Assert.Single(list.EnumerateArray());
        Assert.Equal(bot.GetProperty("id").GetString(), only.GetProperty("id").GetString());
        Assert.Equal("Be brief.", only.GetProperty("instructions").GetString());
        Assert.Equal("blue", only.GetProperty("color").GetString());
    }

    [Fact]
    public async Task A_rename_persists()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = await PersonalSpaceAsync(client);
        var botId = (await CreateAsync(client, spaceId, "Helper")).GetProperty("id").GetString();

        var saved = await client.PutAsJsonAsync($"/api/spaces/{spaceId}/bots/{botId}", new { name = "Renamed", instructions = "New text.", thinkingLevel = "high" });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        var read = await client.GetFromJsonAsync<JsonElement>($"/api/spaces/{spaceId}/bots/{botId}");
        Assert.Equal("Renamed", read.GetProperty("name").GetString());
        Assert.Equal("New text.", read.GetProperty("instructions").GetString());
        Assert.Equal("high", read.GetProperty("thinkingLevel").GetString());
    }

    [Fact]
    public async Task An_archived_bot_leaves_the_list_and_cannot_be_read()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = await PersonalSpaceAsync(client);
        var botId = (await CreateAsync(client, spaceId, "Helper")).GetProperty("id").GetString();

        var archived = await client.DeleteAsync($"/api/spaces/{spaceId}/bots/{botId}");
        Assert.Equal(HttpStatusCode.NoContent, archived.StatusCode);

        var list = await client.GetFromJsonAsync<JsonElement>($"/api/spaces/{spaceId}/bots");
        Assert.Empty(list.EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/spaces/{spaceId}/bots/{botId}")).StatusCode);
    }

    [Fact]
    public async Task A_non_member_gets_403_on_every_route()
    {
        var (owner, _, _) = await TestAccounts.SignUpAsync(api);
        var (stranger, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = await PersonalSpaceAsync(owner);
        var botId = (await CreateAsync(owner, spaceId, "Helper")).GetProperty("id").GetString();
        var path = $"/api/spaces/{spaceId}/bots";

        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.PostAsJsonAsync(path, new { name = "X" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.GetAsync($"{path}/{botId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.PutAsJsonAsync($"{path}/{botId}", new { name = "X" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.DeleteAsync($"{path}/{botId}")).StatusCode);
    }

    [Fact]
    public async Task Invalid_input_is_a_400_and_a_bot_of_another_space_is_a_404()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var personal = await PersonalSpaceAsync(client);
        var team = (await (await client.PostAsJsonAsync("/api/spaces", new { name = "Team" })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString();
        var botId = (await CreateAsync(client, personal, "Helper")).GetProperty("id").GetString();

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync($"/api/spaces/{personal}/bots", new { name = " " })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync($"/api/spaces/{personal}/bots", new { name = "X", thinkingLevel = "extreme" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync($"/api/spaces/{personal}/bots", new { name = "X", computerId = Guid.NewGuid() })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/spaces/{team}/bots/{botId}")).StatusCode);
    }
}
