using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Autobots.Api.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public sealed class AuthTests(ApiFixture api)
{
    [Fact]
    public async Task Sign_up_then_sign_in_then_me_returns_the_account()
    {
        var (client, email, _) = await TestAccounts.SignUpAsync(api);

        var me = await client.GetFromJsonAsync<JsonElement>("/api/me");

        Assert.Equal(email, me.GetProperty("email").GetString());
        Assert.False(me.GetProperty("isAdmin").GetBoolean());
    }

    [Fact]
    public async Task A_wrong_password_returns_401()
    {
        var (_, email, _) = await TestAccounts.SignUpAsync(api);

        var response = await api.CreateClient().PostAsJsonAsync("/api/auth/sign-in", new { email, password = "wrong password" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_duplicate_email_returns_409()
    {
        var (_, email, _) = await TestAccounts.SignUpAsync(api);

        var response = await api.CreateClient().PostAsJsonAsync("/api/auth/sign-up", new { email, password = TestAccounts.Password, name = "Again" });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Me_without_a_session_returns_401()
    {
        var response = await api.CreateClient().GetAsync("/api/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
