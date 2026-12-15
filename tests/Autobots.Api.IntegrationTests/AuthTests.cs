using System.Net;
using System.Net.Http.Json;
using Autobots.Serialization;
using Newtonsoft.Json.Linq;

namespace Autobots.Api.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public sealed class AuthTests(ApiFixture api)
{
    [Fact]
    public async Task Sign_up_then_sign_in_then_me_returns_the_account()
    {
        var (client, email, _) = await TestAccounts.SignUpAsync(api);

        var me = await client.GetTokenAsync("/api/me");

        Assert.Equal(email, me.Prop("email").Str());
        Assert.False(me.Prop("isAdmin").Bool());
    }

    [Fact]
    public async Task A_wrong_password_returns_401()
    {
        var (_, email, _) = await TestAccounts.SignUpAsync(api);

        var response = await api.CreateClient().PostJsonAsync("/api/auth/sign-in", new { email, password = "wrong password" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_duplicate_email_returns_409()
    {
        var (_, email, _) = await TestAccounts.SignUpAsync(api);

        var response = await api.CreateClient().PostJsonAsync("/api/auth/sign-up", new { email, password = TestAccounts.Password, name = "Again" });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Me_without_a_session_returns_401()
    {
        var response = await api.CreateClient().GetAsync("/api/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
