using System.Net;
using System.Net.Http.Json;
using Autobots.Serialization;
using Newtonsoft.Json.Linq;

namespace Autobots.Api.IntegrationTests;

/// <summary>
/// These tests cover what runs without a browser. A real registration and sign-in need an authenticator,
/// so a person must check that ceremony in a browser.
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed class PasskeyTests(ApiFixture api)
{
    [Fact]
    public async Task Creation_options_carry_a_challenge_and_the_account()
    {
        var (client, email, _) = await TestAccounts.SignUpAsync(api);

        var response = await client.PostAsync("/api/passkeys/creation-options", null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var options = await response.Content.ReadTokenAsync(TestContext.Current.CancellationToken);
        Assert.False(string.IsNullOrEmpty(options.Prop("challenge").Str()));
        Assert.Equal(email, options.Prop("user").Prop("name").Str());
    }

    [Fact]
    public async Task Request_options_need_no_session_and_carry_a_challenge()
    {
        var response = await api.CreateClient().PostAsync("/api/passkeys/request-options", null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var options = await response.Content.ReadTokenAsync(TestContext.Current.CancellationToken);
        Assert.False(string.IsNullOrEmpty(options.Prop("challenge").Str()));
    }

    [Fact]
    public async Task A_bad_credential_does_not_register_or_sign_in()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        await client.PostAsync("/api/passkeys/creation-options", null, TestContext.Current.CancellationToken);
        var fake = Json.Parse("""{"id":"AAAA","rawId":"AAAA","type":"public-key","response":{}}""");

        var register = await client.PostJsonAsync("/api/passkeys", new { credential = fake, name = "Phone" }, TestContext.Current.CancellationToken);
        var anonymous = api.CreateClient();
        await anonymous.PostAsync("/api/passkeys/request-options", null, TestContext.Current.CancellationToken);
        var signIn = await anonymous.PostJsonAsync("/api/passkeys/sign-in", new { credential = fake }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, register.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, signIn.StatusCode);
        var list = await client.GetTokenAsync("/api/passkeys", TestContext.Current.CancellationToken);
        Assert.Empty(list.Items());
    }

    [Fact]
    public async Task Managing_passkeys_needs_a_session_and_an_unknown_passkey_is_404()
    {
        var anonymous = api.CreateClient();
        var (client, _, _) = await TestAccounts.SignUpAsync(api);

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/passkeys", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync("/api/passkeys/creation-options", null, TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync("/api/passkeys/AAAA", TestContext.Current.CancellationToken)).StatusCode);
    }
}
