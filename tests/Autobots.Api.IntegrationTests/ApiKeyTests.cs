using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Autobots.Serialization;
using Newtonsoft.Json.Linq;

namespace Autobots.Api.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public sealed class ApiKeyTests(ApiFixture api)
{
    private static async Task<(Guid Id, string Secret)> CreateKeyAsync(HttpClient client, string name = "CLI")
    {
        var response = await client.PostJsonAsync("/api/api-keys", new { name }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadTokenAsync(TestContext.Current.CancellationToken);
        return (body.Prop("id").Guid(), body.Prop("secret").Str()!);
    }

    private HttpClient KeyClient(string secret)
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        return client;
    }

    [Fact]
    public async Task A_new_key_works_as_a_bearer_token_on_me()
    {
        var (client, email, _) = await TestAccounts.SignUpAsync(api);
        var (_, secret) = await CreateKeyAsync(client);

        var me = await KeyClient(secret).GetTokenAsync("/api/me", TestContext.Current.CancellationToken);

        Assert.Equal(email, me.Prop("email").Str());
    }

    [Fact]
    public async Task The_list_never_returns_the_secret_and_shows_the_prefix()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var (id, secret) = await CreateKeyAsync(client, "Laptop");

        var text = await client.GetStringAsync("/api/api-keys", TestContext.Current.CancellationToken);

        Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
        var item = Json.Parse(text).Items().Single();
        Assert.Equal(id, item.Prop("id").Guid());
        Assert.Equal("Laptop", item.Prop("name").Str());
        Assert.Equal(secret[..8], item.Prop("prefix").Str());
        Assert.Equal(JTokenType.Null, item.Prop("revokedAt").Type);
    }

    [Fact]
    public async Task A_revoked_key_returns_401()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var (id, secret) = await CreateKeyAsync(client);
        var keyClient = KeyClient(secret);
        Assert.Equal(HttpStatusCode.OK, (await keyClient.GetAsync("/api/me", TestContext.Current.CancellationToken)).StatusCode);

        var revoked = await client.DeleteAsync($"/api/api-keys/{id}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await keyClient.GetAsync("/api/me", TestContext.Current.CancellationToken)).StatusCode);
        var list = await client.GetTokenAsync("/api/api-keys", TestContext.Current.CancellationToken);
        Assert.NotEqual(JTokenType.Null, list.At(0).Prop("revokedAt").Type);
    }

    [Fact]
    public async Task An_unknown_key_returns_401()
    {
        var response = await KeyClient("ab_not-a-real-key").GetAsync("/api/me", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Another_account_cannot_revoke_or_see_a_key()
    {
        var (owner, _, _) = await TestAccounts.SignUpAsync(api);
        var (other, _, _) = await TestAccounts.SignUpAsync(api);
        var (id, secret) = await CreateKeyAsync(owner);

        var revoke = await other.DeleteAsync($"/api/api-keys/{id}", TestContext.Current.CancellationToken);
        var list = await other.GetTokenAsync("/api/api-keys", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, revoke.StatusCode);
        Assert.Empty(list.Items());
        Assert.Equal(HttpStatusCode.OK, (await KeyClient(secret).GetAsync("/api/me", TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task A_key_needs_a_name_and_a_session()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);

        var blank = await client.PostJsonAsync("/api/api-keys", new { name = " " }, TestContext.Current.CancellationToken);
        var anonymous = await api.CreateClient().GetAsync("/api/api-keys", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, blank.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }
}
