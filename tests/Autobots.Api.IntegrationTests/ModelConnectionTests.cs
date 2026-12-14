using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Autobots.Data.Persistence;
using Autobots.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Autobots.Api.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public sealed class ModelConnectionTests(ApiFixture api)
{
    private const string PlainKey = "sk-plain-secret-value";

    private static async Task<string> PersonalSpaceAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/spaces")).EnumerateArray().First().GetProperty("id").GetString()!;

    private static async Task<string> AddAsync(HttpClient client, string name, string kind = "anthropic", string? baseUrl = null)
    {
        var response = await client.PostAsJsonAsync("/api/model-connections", new { name, kind, baseUrl, apiKey = PlainKey, defaultModelId = "m" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
    }

    private AutobotsDbContext OpenDb() =>
        new(DatabaseOptions.Configure(new DbContextOptionsBuilder<AutobotsDbContext>(), api.ConnectionString).Options);

    [Fact]
    public async Task The_key_is_encrypted_in_the_database_and_never_returned()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);

        var id = await AddAsync(client, "Claude");

        var listed = await client.GetStringAsync("/api/model-connections");
        Assert.DoesNotContain(PlainKey, listed);
        var item = JsonDocument.Parse(listed).RootElement.EnumerateArray().Single();
        Assert.True(item.GetProperty("hasApiKey").GetBoolean());
        Assert.False(item.TryGetProperty("apiKey", out _));

        await using var db = OpenDb();
        var stored = (await db.ModelConnections.SingleAsync(c => c.Id == Guid.Parse(id))).EncryptedApiKey;
        Assert.False(string.IsNullOrEmpty(stored));
        Assert.DoesNotContain(PlainKey, stored);
    }

    [Fact]
    public async Task An_update_without_a_key_keeps_the_stored_key()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var id = await AddAsync(client, "Claude");
        await using var db = OpenDb();
        var before = (await db.ModelConnections.SingleAsync(c => c.Id == Guid.Parse(id))).EncryptedApiKey;

        var saved = await client.PutAsJsonAsync($"/api/model-connections/{id}", new { name = "Renamed", kind = "anthropic" });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        await using var after = OpenDb();
        var row = await after.ModelConnections.SingleAsync(c => c.Id == Guid.Parse(id));
        Assert.Equal("Renamed", row.Name);
        Assert.Equal(before, row.EncryptedApiKey);
    }

    [Fact]
    public async Task Another_account_cannot_see_or_use_a_connection()
    {
        var (owner, _, _) = await TestAccounts.SignUpAsync(api);
        var (other, _, _) = await TestAccounts.SignUpAsync(api);
        var id = await AddAsync(owner, "Mine");

        Assert.Empty((await other.GetFromJsonAsync<JsonElement>("/api/model-connections")).EnumerateArray());
        var test = await other.PostAsJsonAsync($"/api/model-connections/{id}/test", new { });
        Assert.Equal(HttpStatusCode.NotFound, test.StatusCode);
        var role = await other.PutAsJsonAsync("/api/model-roles/main", new { connectionId = id, modelId = "m" });
        Assert.Equal(HttpStatusCode.NotFound, role.StatusCode);
    }

    [Fact]
    public async Task A_connection_needs_a_supported_provider_and_a_valid_address()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);

        var unknown = await client.PostAsJsonAsync("/api/model-connections", new { name = "x", kind = "nope" });
        var noUrl = await client.PostAsJsonAsync("/api/model-connections", new { name = "x", kind = "openai-compatible" });

        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noUrl.StatusCode);
    }

    [Fact]
    public async Task A_space_override_beats_the_account_default_in_the_effective_roles()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = await PersonalSpaceAsync(client);
        var account = await AddAsync(client, "Account model", "openai-compatible", "http://ollama.test/v1");
        var space = await AddAsync(client, "Space model");
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync("/api/model-roles/main", new { connectionId = account, modelId = "a" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync("/api/model-roles/approval", new { connectionId = account, modelId = "b" })).StatusCode);

        var before = await client.GetFromJsonAsync<JsonElement>($"/api/spaces/{spaceId}/model-roles");
        Assert.Equal(["a", "b"], before.GetProperty("effective").EnumerateArray().Select(r => r.GetProperty("modelId").GetString()));

        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync($"/api/spaces/{spaceId}/model-roles/main", new { connectionId = space, modelId = "s" })).StatusCode);
        var after = await client.GetFromJsonAsync<JsonElement>($"/api/spaces/{spaceId}/model-roles");
        var main = after.GetProperty("effective").EnumerateArray().First(r => r.GetProperty("role").GetString() == "main");
        Assert.Equal("s", main.GetProperty("modelId").GetString());
        Assert.Equal("space", main.GetProperty("source").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/spaces/{spaceId}/model-roles/main")).StatusCode);
        var cleared = await client.GetFromJsonAsync<JsonElement>($"/api/spaces/{spaceId}/model-roles");
        Assert.Equal("a", cleared.GetProperty("effective").EnumerateArray().First().GetProperty("modelId").GetString());
    }

    [Fact]
    public async Task Role_resolution_returns_the_space_override_with_the_plain_key_and_falls_back_to_the_account()
    {
        var (client, _, accountId) = await TestAccounts.SignUpAsync(api);
        var spaceId = Guid.Parse(await PersonalSpaceAsync(client));
        var account = await AddAsync(client, "Account model", "openai-compatible", "http://ollama.test/v1");
        var space = await AddAsync(client, "Space model");
        await client.PutAsJsonAsync("/api/model-roles/main", new { connectionId = account, modelId = "a" });
        await client.PutAsJsonAsync($"/api/spaces/{spaceId}/model-roles/main", new { connectionId = space, modelId = "s" });
        await client.PutAsJsonAsync("/api/model-roles/approval", new { connectionId = account, modelId = "b" });

        using var scope = api.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<ModelConnectionService>();

        var main = await service.ResolveAsync(spaceId, Guid.Parse(accountId), ModelRoles.Main, default);
        var approval = await service.ResolveAsync(spaceId, Guid.Parse(accountId), ModelRoles.Approval, default);
        var none = await service.ResolveAsync(spaceId, Guid.Parse(accountId), ModelRoles.ComputerUse, default);

        Assert.Equal("s", main!.ModelId);
        Assert.Equal("anthropic", main.Kind);
        Assert.Equal(PlainKey, main.Endpoint.ApiKey);
        Assert.Equal("b", approval!.ModelId);
        Assert.Equal("openai-compatible", approval.Kind);
        Assert.Null(none);
    }
}
