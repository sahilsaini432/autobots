using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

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
        var options = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.False(string.IsNullOrEmpty(options.GetProperty("challenge").GetString()));
        Assert.Equal(email, options.GetProperty("user").GetProperty("name").GetString());
    }

    [Fact]
    public async Task Request_options_need_no_session_and_carry_a_challenge()
    {
        var response = await api.CreateClient().PostAsync("/api/passkeys/request-options", null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var options = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.False(string.IsNullOrEmpty(options.GetProperty("challenge").GetString()));
    }

    [Fact]
    public async Task A_bad_credential_does_not_register_or_sign_in()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        await client.PostAsync("/api/passkeys/creation-options", null, TestContext.Current.CancellationToken);
        var fake = JsonDocument.Parse("""{"id":"AAAA","rawId":"AAAA","type":"public-key","response":{}}""").RootElement;

        var register = await client.PostAsJsonAsync("/api/passkeys", new { credential = fake, name = "Phone" }, TestContext.Current.CancellationToken);
        var anonymous = api.CreateClient();
        await anonymous.PostAsync("/api/passkeys/request-options", null, TestContext.Current.CancellationToken);
        var signIn = await anonymous.PostAsJsonAsync("/api/passkeys/sign-in", new { credential = fake }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, register.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, signIn.StatusCode);
        var list = await client.GetFromJsonAsync<JsonElement>("/api/passkeys", TestContext.Current.CancellationToken);
        Assert.Equal(0, list.GetArrayLength());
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
