using System.Net.Http.Headers;
using System.Net.Http.Json;
using Autobots.Serialization;
using Newtonsoft.Json.Linq;

namespace Autobots.Api.IntegrationTests;

internal static class TestAccounts
{
    public const string Password = "correct horse battery";

    public static string NewEmail() => $"user-{Guid.NewGuid():N}@example.test";

    /// <summary>Signs up a new account and returns a client that carries its bearer token.</summary>
    public static async Task<(HttpClient Client, string Email, string Id)> SignUpAsync(ApiFixture api)
    {
        var anonymous = api.CreateClient();
        var email = NewEmail();
        var created = await anonymous.PostJsonAsync("/api/auth/sign-up", new { email, password = Password, name = "Test" });
        Assert.Equal(System.Net.HttpStatusCode.Created, created.StatusCode);

        var client = api.CreateClient();
        var signIn = await client.PostJsonAsync("/api/auth/sign-in", new { email, password = Password });
        signIn.EnsureSuccessStatusCode();
        var token = (await signIn.Content.ReadTokenAsync()).Prop("accessToken").Str();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var me = await client.GetTokenAsync("/api/me");
        return (client, email, me.Prop("id").Str()!);
    }
}
