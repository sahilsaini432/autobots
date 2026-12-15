using System.Net;
using System.Net.Http.Json;
using Autobots.Serialization;
using Newtonsoft.Json.Linq;

namespace Autobots.Api.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public sealed class SpaceTests(ApiFixture api)
{
    private static async Task<JToken> ListAsync(HttpClient client) => await client.GetTokenAsync("/api/spaces");

    [Fact]
    public async Task A_new_account_has_a_personal_space_it_owns()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);

        var spaces = await ListAsync(client);

        var only = Assert.Single(spaces.Items());
        Assert.Equal("personal", only.Prop("kind").Str());
        Assert.Equal("owner", only.Prop("role").Str());
    }

    [Fact]
    public async Task An_owner_invites_a_member_who_sees_the_space_but_cannot_remove_the_owner()
    {
        var (a, _, aId) = await TestAccounts.SignUpAsync(api);
        var (b, bEmail, _) = await TestAccounts.SignUpAsync(api);

        var created = await a.PostJsonAsync("/api/spaces", new { name = "Team" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var space = await created.Content.ReadTokenAsync();
        Assert.Equal("team", space.Prop("kind").Str());
        var spaceId = space.Prop("id").Str();

        var invited = await a.PostJsonAsync($"/api/spaces/{spaceId}/members", new { email = bEmail, role = "member" });
        Assert.Equal(HttpStatusCode.Created, invited.StatusCode);

        var seen = (await ListAsync(b)).Items().Single(s => s.Prop("id").Str() == spaceId);
        Assert.Equal("member", seen.Prop("role").Str());

        var removed = await b.DeleteAsync($"/api/spaces/{spaceId}/members/{aId}");
        Assert.Equal(HttpStatusCode.Forbidden, removed.StatusCode);
    }

    [Fact]
    public async Task A_member_cannot_change_a_role_but_an_owner_can_and_the_last_owner_stays()
    {
        var (a, _, aId) = await TestAccounts.SignUpAsync(api);
        var (b, bEmail, bId) = await TestAccounts.SignUpAsync(api);
        var space = await (await a.PostJsonAsync("/api/spaces", new { name = "Team" })).Content.ReadTokenAsync();
        var spaceId = space.Prop("id").Str();
        await a.PostJsonAsync($"/api/spaces/{spaceId}/members", new { email = bEmail, role = "member" });

        var byMember = await b.PatchJsonAsync($"/api/spaces/{spaceId}/members/{bId}", new { role = "admin" });
        Assert.Equal(HttpStatusCode.Forbidden, byMember.StatusCode);

        var byOwner = await a.PatchJsonAsync($"/api/spaces/{spaceId}/members/{bId}", new { role = "admin" });
        Assert.Equal(HttpStatusCode.OK, byOwner.StatusCode);

        var lastOwner = await a.DeleteAsync($"/api/spaces/{spaceId}/members/{aId}");
        Assert.Equal(HttpStatusCode.Conflict, lastOwner.StatusCode);

        var removed = await a.DeleteAsync($"/api/spaces/{spaceId}/members/{bId}");
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
    }

    [Fact]
    public async Task A_stranger_cannot_invite_into_a_space()
    {
        var (a, _, _) = await TestAccounts.SignUpAsync(api);
        var (stranger, strangerEmail, _) = await TestAccounts.SignUpAsync(api);
        var space = await (await a.PostJsonAsync("/api/spaces", new { name = "Team" })).Content.ReadTokenAsync();

        var response = await stranger.PostJsonAsync($"/api/spaces/{space.Prop("id").Str()}/members", new { email = strangerEmail, role = "member" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
