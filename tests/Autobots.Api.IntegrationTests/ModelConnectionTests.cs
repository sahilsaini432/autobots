using System.Net;
using System.Net.Http.Json;
using Autobots.Serialization;
using Newtonsoft.Json.Linq;
using Autobots.Data.Persistence;
using Autobots.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Autobots.Api.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public sealed class ModelConnectionTests(ApiFixture api)
{
    private const string PlainKey = "sk-plain-secret-value";

    private static async Task<string> PersonalSpaceAsync(HttpClient client) =>
        (await client.GetTokenAsync("/api/spaces")).Items().First().Prop("id").Str()!;

    private static async Task<string> AddAsync(HttpClient client, string name, string kind = "openai-compatible", string? baseUrl = "http://ollama.test/v1")
    {
        var response = await client.PostJsonAsync("/api/model-connections", new { name, kind, baseUrl, apiKey = PlainKey, defaultModelId = "m" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadTokenAsync()).Prop("id").Str()!;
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
        var item = Json.Parse(listed).Items().Single();
        Assert.True(item.Prop("hasApiKey").Bool());
        Assert.False(item.Has("apiKey"));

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

        var saved = await client.PutJsonAsync($"/api/model-connections/{id}", new { name = "Renamed", kind = "openai-compatible", baseUrl = "http://local.test/v1" });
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

        Assert.Empty((await other.GetTokenAsync("/api/model-connections")).Items());
        var test = await other.PostJsonAsync($"/api/model-connections/{id}/test", new { });
        Assert.Equal(HttpStatusCode.NotFound, test.StatusCode);
        var role = await other.PutJsonAsync("/api/model-roles/main", new { connectionId = id, modelId = "m" });
        Assert.Equal(HttpStatusCode.NotFound, role.StatusCode);
    }

    [Fact]
    public async Task A_connection_needs_a_supported_provider_and_a_valid_address()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);

        var unknown = await client.PostJsonAsync("/api/model-connections", new { name = "x", kind = "nope" });
        var noUrl = await client.PostJsonAsync("/api/model-connections", new { name = "x", kind = "openai-compatible" });

        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noUrl.StatusCode);
    }

    [Fact]
    public async Task A_space_override_beats_the_account_default_in_the_effective_roles()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var spaceId = await PersonalSpaceAsync(client);
        var account = await AddAsync(client, "Account model");
        var space = await AddAsync(client, "Space model");
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutJsonAsync("/api/model-roles/main", new { connectionId = account, modelId = "a" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutJsonAsync("/api/model-roles/approval", new { connectionId = account, modelId = "b" })).StatusCode);

        var before = await client.GetTokenAsync($"/api/spaces/{spaceId}/model-roles");
        Assert.Equal(["a", "b"], before.Prop("effective").Items().Select(r => r.Prop("modelId").Str()));

        Assert.Equal(HttpStatusCode.NoContent, (await client.PutJsonAsync($"/api/spaces/{spaceId}/model-roles/main", new { connectionId = space, modelId = "s" })).StatusCode);
        var after = await client.GetTokenAsync($"/api/spaces/{spaceId}/model-roles");
        var main = after.Prop("effective").Items().First(r => r.Prop("role").Str() == "main");
        Assert.Equal("s", main.Prop("modelId").Str());
        Assert.Equal("space", main.Prop("source").Str());

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/spaces/{spaceId}/model-roles/main")).StatusCode);
        var cleared = await client.GetTokenAsync($"/api/spaces/{spaceId}/model-roles");
        Assert.Equal("a", cleared.Prop("effective").Items().First().Prop("modelId").Str());
    }

    [Fact]
    public async Task Role_resolution_returns_the_space_override_with_the_plain_key_and_falls_back_to_the_account()
    {
        var (client, _, accountId) = await TestAccounts.SignUpAsync(api);
        var spaceId = Guid.Parse(await PersonalSpaceAsync(client));
        var account = await AddAsync(client, "Account model");
        var space = await AddAsync(client, "Space model");
        await client.PutJsonAsync("/api/model-roles/main", new { connectionId = account, modelId = "a" });
        await client.PutJsonAsync($"/api/spaces/{spaceId}/model-roles/main", new { connectionId = space, modelId = "s" });
        await client.PutJsonAsync("/api/model-roles/approval", new { connectionId = account, modelId = "b" });

        using var scope = api.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<ModelConnectionService>();

        var main = await service.ResolveAsync(spaceId, Guid.Parse(accountId), null, ModelRoles.Main, default);
        var approval = await service.ResolveAsync(spaceId, Guid.Parse(accountId), null, ModelRoles.Approval, default);
        var none = await service.ResolveAsync(spaceId, Guid.Parse(accountId), null, ModelRoles.ComputerUse, default);

        Assert.Equal("s", main!.ModelId);
        Assert.Equal("openai-compatible", main.Kind);
        Assert.Equal(PlainKey, main.Endpoint.ApiKey);
        Assert.Equal("b", approval!.ModelId);
        Assert.Equal("openai-compatible", approval.Kind);
        Assert.Null(none);
    }

    private static async Task<Guid> AddBotAsync(HttpClient client, Guid spaceId, string connectionId, string modelId)
    {
        var created = await client.PostJsonAsync($"/api/spaces/{spaceId}/bots", new { name = "Helper", modelConnectionId = connectionId, modelId });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return Guid.Parse((await created.Content.ReadTokenAsync()).Prop("id").Str()!);
    }

    [Fact]
    public async Task The_model_of_the_bot_wins_for_the_main_role_and_only_for_it()
    {
        var (client, _, accountId) = await TestAccounts.SignUpAsync(api);
        var spaceId = Guid.Parse(await PersonalSpaceAsync(client));
        var account = await AddAsync(client, "Account model");
        var space = await AddAsync(client, "Space model");
        await client.PutJsonAsync("/api/model-roles/main", new { connectionId = account, modelId = "a" });
        await client.PutJsonAsync($"/api/spaces/{spaceId}/model-roles/main", new { connectionId = space, modelId = "s" });
        await client.PutJsonAsync("/api/model-roles/approval", new { connectionId = account, modelId = "b" });

        var botId = await AddBotAsync(client, spaceId, await AddAsync(client, "Bot model"), "bot-model");

        using var scope = api.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<ModelConnectionService>();

        var main = await service.ResolveAsync(spaceId, Guid.Parse(accountId), botId, ModelRoles.Main, default);
        Assert.Equal("bot-model", main!.ModelId);

        var approval = await service.ResolveAsync(spaceId, Guid.Parse(accountId), botId, ModelRoles.Approval, default);
        Assert.Equal("b", approval!.ModelId);
    }

    [Fact]
    public async Task A_deleted_bot_connection_falls_back_to_the_space_override()
    {
        var (client, _, accountId) = await TestAccounts.SignUpAsync(api);
        var spaceId = Guid.Parse(await PersonalSpaceAsync(client));
        var space = await AddAsync(client, "Space model");
        await client.PutJsonAsync($"/api/spaces/{spaceId}/model-roles/main", new { connectionId = space, modelId = "s" });

        var botConnection = await AddAsync(client, "Bot model");
        var botId = await AddBotAsync(client, spaceId, botConnection, "bot-model");

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/model-connections/{botConnection}")).StatusCode);

        using var scope = api.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<ModelConnectionService>();
        var resolved = await service.ResolveAsync(spaceId, Guid.Parse(accountId), botId, ModelRoles.Main, default);
        Assert.Equal("s", resolved!.ModelId);
    }

    [Fact]
    public async Task A_bot_model_stops_working_when_the_owner_of_its_connection_leaves_the_space()
    {
        var (client, _, accountId) = await TestAccounts.SignUpAsync(api);
        var spaceId = Guid.Parse(await PersonalSpaceAsync(client));
        var account = await AddAsync(client, "Account model");
        await client.PutJsonAsync("/api/model-roles/main", new { connectionId = account, modelId = "a" });

        var botId = await AddBotAsync(client, spaceId, await AddAsync(client, "Bot model"), "bot-model");

        // The owner leaves the space: the membership row is gone.
        await using var db = OpenDb();
        var member = await db.SpaceMembers.SingleAsync(m => m.SpaceId == spaceId && m.AccountId == Guid.Parse(accountId));
        db.SpaceMembers.Remove(member);
        await db.SaveChangesAsync();

        using var scope = api.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<ModelConnectionService>();
        var resolved = await service.ResolveAsync(spaceId, Guid.Parse(accountId), botId, ModelRoles.Main, default);
        Assert.Equal("a", resolved!.ModelId);
    }

    [Fact]
    public async Task A_connection_lists_the_models_of_its_server()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        app.MapGet("/v1/models", () => Results.Json(new { data = new[] { new { id = "m-one" }, new { id = "m-two" } } }));
        await app.StartAsync();
        var server = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();

        var local = await AddAsync(client, "Local", baseUrl: $"{server}/v1");
        var listed = await client.GetTokenAsync($"/api/model-connections/{local}/models");
        Assert.Equal(["m-one", "m-two"], listed.Prop("models").Items().Select(m => m.Str()));
    }

    [Fact]
    public async Task A_connection_without_a_name_uses_the_host_of_the_address_as_its_name()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);

        var created = await client.PostJsonAsync("/api/model-connections", new { name = "", kind = "openai-compatible", baseUrl = "https://example.test/api/v1", defaultModelId = "m" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal("example.test", (await created.Content.ReadTokenAsync()).Prop("name").Str());
    }

    [Fact]
    public async Task Removed_provider_kinds_are_rejected()
    {
        var (client, _, _) = await TestAccounts.SignUpAsync(api);

        var anthropic = await client.PostJsonAsync("/api/model-connections", new { name = "x", kind = "anthropic" });
        var openrouter = await client.PostJsonAsync("/api/model-connections", new { name = "x", kind = "openrouter", baseUrl = "https://openrouter.test/api/v1" });

        Assert.Equal(HttpStatusCode.BadRequest, anthropic.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, openrouter.StatusCode);
    }
}
