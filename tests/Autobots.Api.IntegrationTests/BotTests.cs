using System.Net;
using System.Net.Http.Json;
using Autobots.Serialization;
using Microsoft.Extensions.DependencyInjection;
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

    private static async Task<string> AddConnectionAsync(HttpClient client)
    {
        var response = await client.PostJsonAsync("/api/model-connections", new { name = "Bot model", kind = "openai-compatible", baseUrl = "http://ollama.test/v1", apiKey = "sk-test", defaultModelId = "m" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadTokenAsync()).Prop("id").Str()!;
    }

    private async Task JoinAsync(string spaceId, string accountId)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<Autobots.Data.Persistence.AutobotsDbContext>();
        db.SpaceMembers.Add(new Autobots.Data.Entities.SpaceMember { SpaceId = Guid.Parse(spaceId), AccountId = Guid.Parse(accountId), Role = "member" });
        await db.SaveChangesAsync();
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

    [Fact]
    public async Task A_bot_saves_its_model_connection_and_model()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = await PersonalSpaceAsync(client);
        var connection = await AddConnectionAsync(client);

        var created = await client.PostJsonAsync($"/api/spaces/{spaceId}/bots", new { name = "Helper", modelConnectionId = connection, modelId = "gpt-test" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var bot = await created.Content.ReadTokenAsync();
        Assert.Equal(connection, bot.Prop("modelConnectionId").Str());
        Assert.Equal("gpt-test", bot.Prop("modelId").Str());

        var read = await client.GetTokenAsync($"/api/spaces/{spaceId}/bots/{bot.Prop("id").Str()}");
        Assert.Equal(connection, read.Prop("modelConnectionId").Str());
        Assert.Equal("gpt-test", read.Prop("modelId").Str());
    }

    [Fact]
    public async Task A_connection_needs_a_model_and_a_model_without_a_connection_is_dropped()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = await PersonalSpaceAsync(client);
        var connection = await AddConnectionAsync(client);

        var noModel = await client.PostJsonAsync($"/api/spaces/{spaceId}/bots", new { name = "Helper", modelConnectionId = connection });
        Assert.Equal(HttpStatusCode.BadRequest, noModel.StatusCode);

        var bot = await (await client.PostJsonAsync($"/api/spaces/{spaceId}/bots", new { name = "Helper", modelId = "gpt-test" })).Content.ReadTokenAsync();
        Assert.Null(bot["modelConnectionId"]?.Value<string>());
        Assert.Null(bot["modelId"]?.Value<string>());
    }

    [Fact]
    public async Task A_member_cannot_select_the_connection_of_another_member()
    {
        var (owner, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = await PersonalSpaceAsync(owner);
        var ownerConnection = await AddConnectionAsync(owner);
        var botId = (await CreateAsync(owner, spaceId, "Helper")).Prop("id").Str();
        var path = $"/api/spaces/{spaceId}/bots/{botId}";

        var (mate, _, mateId) = await TestAccounts.SignUpAsync(api);
        var mateConnection = await AddConnectionAsync(mate);
        await JoinAsync(spaceId, mateId);

        // The connection belongs to the owner, so the member cannot pick it.
        Assert.Equal(HttpStatusCode.BadRequest, (await mate.PutJsonAsync(path, new { name = "Helper", modelConnectionId = ownerConnection, modelId = "m" })).StatusCode);

        // The member can pick a connection of their own.
        Assert.Equal(HttpStatusCode.OK, (await mate.PutJsonAsync(path, new { name = "Helper", modelConnectionId = mateConnection, modelId = "m" })).StatusCode);

        // The bot keeps a choice of another member: a save that sends the same connection and model works.
        Assert.Equal(HttpStatusCode.OK, (await owner.PutJsonAsync(path, new { name = "Helper", modelConnectionId = ownerConnection, modelId = "o" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await mate.PutJsonAsync(path, new { name = "Renamed", modelConnectionId = ownerConnection, modelId = "o" })).StatusCode);
        Assert.Equal("Renamed", (await mate.GetTokenAsync(path)).Prop("name").Str());
    }
}
