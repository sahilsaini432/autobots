using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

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
        var created = await anonymous.PostAsJsonAsync("/api/auth/sign-up", new { email, password = Password, name = "Test" });
        Assert.Equal(System.Net.HttpStatusCode.Created, created.StatusCode);

        var client = api.CreateClient();
        var signIn = await client.PostAsJsonAsync("/api/auth/sign-in", new { email, password = Password });
        signIn.EnsureSuccessStatusCode();
        var token = (await signIn.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var me = await client.GetFromJsonAsync<JsonElement>("/api/me");
        return (client, email, me.GetProperty("id").GetString()!);
    }
}
