using System.Net;
using System.Net.Http.Json;
using Autobots.Serialization;
using Newtonsoft.Json.Linq;

namespace Autobots.Api.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public sealed class BotTests(ApiFixture api)
{
    private static async Task<string> PersonalSpaceAsync(HttpClient client) =>
        (await client.GetTokenAsync("/api/spaces")).Items().First().Prop("id").Str()!;

    private static async Task<JToken> CreateAsync(HttpClient client, string spaceId, string name)
    {
        var response = await client.PostJsonAsync($"/api/spaces/{spaceId}/bots", new { name, instructions = "Be brief.", color = "blue" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.Content.ReadTokenAsync();
    }

    [Fact]
    public async Task A_created_bot_appears_in_the_list_with_its_settings()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = await PersonalSpaceAsync(client);

        var bot = await CreateAsync(client, spaceId, "  Helper ");

        Assert.Equal("Helper", bot.Prop("name").Str());
        var list = await client.GetTokenAsync($"/api/spaces/{spaceId}/bots");
        var only = Assert.Single(list.Items());
        Assert.Equal(bot.Prop("id").Str(), only.Prop("id").Str());
        Assert.Equal("Be brief.", only.Prop("instructions").Str());
        Assert.Equal("blue", only.Prop("color").Str());
    }

    [Fact]
    public async Task A_rename_persists()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = await PersonalSpaceAsync(client);
        var botId = (await CreateAsync(client, spaceId, "Helper")).Prop("id").Str();

        var saved = await client.PutJsonAsync($"/api/spaces/{spaceId}/bots/{botId}", new { name = "Renamed", instructions = "New text.", thinkingLevel = "high" });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        var read = await client.GetTokenAsync($"/api/spaces/{spaceId}/bots/{botId}");
        Assert.Equal("Renamed", read.Prop("name").Str());
        Assert.Equal("New text.", read.Prop("instructions").Str());
        Assert.Equal("high", read.Prop("thinkingLevel").Str());
    }

    [Fact]
    public async Task A_deleted_bot_and_its_chats_are_gone()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = await PersonalSpaceAsync(client);
        var botId = (await CreateAsync(client, spaceId, "Helper")).Prop("id").Str();
        var thread = await client.PostJsonAsync($"/api/spaces/{spaceId}/threads", new { botId });
        var threadId = (await thread.Content.ReadTokenAsync()).Prop("id").Str();

        var deleted = await client.DeleteAsync($"/api/spaces/{spaceId}/bots/{botId}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        Assert.Empty((await client.GetTokenAsync($"/api/spaces/{spaceId}/bots")).Items());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/spaces/{spaceId}/bots/{botId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/spaces/{spaceId}/threads/{threadId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/spaces/{spaceId}/bots/{botId}")).StatusCode);
    }

    [Fact]
    public async Task A_new_bot_has_no_computer_unless_asked_and_an_update_without_the_field_keeps_the_choice()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = await PersonalSpaceAsync(client);
        var path = $"/api/spaces/{spaceId}/bots";

        var plain = await CreateAsync(client, spaceId, "Plain");
        Assert.False(plain.Prop("usesComputer").Value<bool>());

        var response = await client.PostJsonAsync(path, new { name = "With computer", usesComputer = true });
        var bot = await response.Content.ReadTokenAsync();
        Assert.True(bot.Prop("usesComputer").Value<bool>());

        var renamed = await (await client.PutJsonAsync($"{path}/{bot.Prop("id").Str()}", new { name = "Renamed" })).Content.ReadTokenAsync();
        Assert.True(renamed.Prop("usesComputer").Value<bool>());
    }

    [Fact]
    public async Task A_non_member_gets_403_on_every_route()
    {
        var (owner, _, _) = await TestAccounts.SignUpAsync(api);
        var (stranger, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = await PersonalSpaceAsync(owner);
        var botId = (await CreateAsync(owner, spaceId, "Helper")).Prop("id").Str();
        var path = $"/api/spaces/{spaceId}/bots";

        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.PostJsonAsync(path, new { name = "X" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.GetAsync($"{path}/{botId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.PutJsonAsync($"{path}/{botId}", new { name = "X" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.DeleteAsync($"{path}/{botId}")).StatusCode);
    }

    [Fact]
    public async Task Invalid_input_is_a_400_and_a_bot_of_another_space_is_a_404()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var personal = await PersonalSpaceAsync(client);
        var team = (await (await client.PostJsonAsync("/api/spaces", new { name = "Team" })).Content.ReadTokenAsync()).Prop("id").Str();
        var botId = (await CreateAsync(client, personal, "Helper")).Prop("id").Str();

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostJsonAsync($"/api/spaces/{personal}/bots", new { name = " " })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostJsonAsync($"/api/spaces/{personal}/bots", new { name = "X", thinkingLevel = "extreme" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostJsonAsync($"/api/spaces/{personal}/bots", new { name = "X", computerId = Guid.NewGuid() })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/spaces/{team}/bots/{botId}")).StatusCode);
    }
}
