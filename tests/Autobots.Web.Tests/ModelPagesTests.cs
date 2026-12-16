using System.Net;
using System.Text;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Autobots.Web.Tests;

public sealed partial class ModelPagesTests
{
    private sealed class FakeModels : IModelApiClient
    {
        public IReadOnlyList<ModelConnectionInfo> Connections { get; set; } = [];

        public List<string> Calls { get; } = [];

        public Task<IReadOnlyList<ProviderInfo>> ProvidersAsync(CancellationToken c) =>
            Task.FromResult<IReadOnlyList<ProviderInfo>>(
            [
                new("anthropic", "Anthropic", false, null, 1, "claude-haiku-5-5"),
                new("openrouter", "OpenRouter", false, "https://openrouter.ai/api/v1", 3, "anthropic/claude-haiku-5.5"),
                new("github-copilot", "GitHub Copilot", false, null, null, null, new("device-code", "Sign in with GitHub Copilot", "Copilot")),
                new("ollama", "Ollama", true, "http://localhost:11434/v1"),
            ]);

        public Task<IReadOnlyList<ModelConnectionInfo>> ConnectionsAsync(CancellationToken c) => Task.FromResult(Connections);

        public Task<ModelWriteResult> CreateConnectionAsync(ConnectionInput input, CancellationToken c) => Task.FromResult(new ModelWriteResult(true, null));

        public Task<ModelOAuthStartResult> StartOAuthAsync(string provider, string name, string? defaultModelId, CancellationToken c) =>
            Task.FromResult(new ModelOAuthStartResult(false, null, "Not configured."));

        public Task<ModelOAuthStatusResult> OAuthStatusAsync(Guid loginId, CancellationToken c) =>
            Task.FromResult(new ModelOAuthStatusResult(false, null, "Not configured."));

        public Task<ModelOAuthCompleteResult> CompleteOAuthAsync(Guid loginId, string code, CancellationToken c) =>
            Task.FromResult(new ModelOAuthCompleteResult(false, null, "Not configured."));

        public Task<ModelWriteResult> UpdateConnectionAsync(Guid id, ConnectionInput input, CancellationToken c)
        {
            Calls.Add($"update {id} {input.Name} {input.BaseUrl}");
            return Task.FromResult(new ModelWriteResult(true, null));
        }

        public Task<ModelListInfo> ModelsAsync(Guid id, CancellationToken c) => Task.FromResult(new ModelListInfo(["m-one", "m-two"], null));

        public Task<ModelWriteResult> DeleteConnectionAsync(Guid id, CancellationToken c) => Task.FromResult(new ModelWriteResult(true, null));

        public Task<ModelTestResult> TestConnectionAsync(Guid id, CancellationToken c) => Task.FromResult(new ModelTestResult(true, "The connection works."));

        public Task<IReadOnlyList<RoleInfo>> AccountRolesAsync(CancellationToken c) => Task.FromResult<IReadOnlyList<RoleInfo>>([]);

        public Task<SpaceRolesInfo> SpaceRolesAsync(Guid spaceId, CancellationToken c) => Task.FromResult(new SpaceRolesInfo([], []));

        public Task<ModelWriteResult> SetRoleAsync(Guid? spaceId, string role, Guid connectionId, string modelId, CancellationToken c) =>
            Task.FromResult(new ModelWriteResult(true, null));

        public Task<ModelWriteResult> ClearRoleAsync(Guid? spaceId, string role, CancellationToken c) => Task.FromResult(new ModelWriteResult(true, null));
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Path, string Body)> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Calls.Add((request.Method, request.RequestUri!.AbsolutePath, body));
            return respond(request, body);
        }
    }

    private static HttpClient Client(WebApplicationFactory<Program> factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

    private static WebApplicationFactory<Program> Factory(FakeModels fake) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.AddShellFakes();
                services.AddScoped<IApiClient>(_ => new FakeApiClient { Me = new AccountInfo(Guid.NewGuid(), "a@example.com", "Ada") });
                services.AddScoped<IModelApiClient>(_ => fake);
            }));

    [Fact]
    public async Task The_models_page_lists_connections_and_providers_by_label_and_never_shows_an_id_or_key()
    {
        var connection = new ModelConnectionInfo(Guid.NewGuid(), "My Claude", "anthropic", null, "m", true);
        using var factory = Factory(new FakeModels { Connections = [connection] });

        using var response = await Client(factory).GetAsync("/settings/models", TestContext.Current.CancellationToken);

        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("My Claude", body, StringComparison.Ordinal);
        Assert.Contains($"href=\"/settings/models/connections/{connection.Id}\"", body, StringComparison.Ordinal);
        Assert.Contains("Main model", body, StringComparison.Ordinal);
        Assert.Contains("data-value=\"openrouter\"", body, StringComparison.Ordinal);
        Assert.Contains("data-value=\"new:ollama\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain($">{connection.Id}<", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_provider_page_offers_a_sign_in_or_a_key_form_by_what_the_provider_supports()
    {
        using var factory = Factory(new FakeModels());
        var client = Client(factory);

        var signIn = await (await client.GetAsync("/settings/models/new/github-copilot", TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("Sign in with GitHub Copilot", signIn, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"apiKey\"", signIn, StringComparison.Ordinal);

        var key = await (await client.GetAsync("/settings/models/new/ollama", TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("name=\"apiKey\"", key, StringComparison.Ordinal);
        Assert.Contains("value=\"http://localhost:11434/v1\"", key, StringComparison.Ordinal);

        var recommended = await (await client.GetAsync("/settings/models/new/anthropic", TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("value=\"claude-haiku-5-5\"", recommended, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"baseUrl\"", recommended, StringComparison.Ordinal);

        using var missing = await client.GetAsync("/settings/models/new/nothing", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task A_connection_page_confirms_a_disconnect_and_a_rename_keeps_the_address()
    {
        var connection = new ModelConnectionInfo(Guid.NewGuid(), "Local", "ollama", "http://host/v1", "m", false);
        var fake = new FakeModels { Connections = [connection] };
        using var factory = Factory(fake);
        var client = Client(factory);

        var page = await (await client.GetAsync($"/settings/models/connections/{connection.Id}", TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("This removes the connection from every space.", page, StringComparison.Ordinal);

        using var saved = await PostFormAsync(client, $"/settings/models/connections/{connection.Id}", $"/settings/models/connections/{connection.Id}/update",
            new() { ["name"] = "Renamed", ["defaultModelId"] = "m" });
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal([$"update {connection.Id} Renamed http://host/v1"], fake.Calls);
    }

    [Fact]
    public async Task Subscription_sign_in_starts_through_the_model_api_without_exposing_credentials()
    {
        var loginId = Guid.NewGuid();
        var handler = new FakeHandler((_, _) => Json(
            $$"""{"loginId":"{{loginId}}","provider":"github-copilot","mode":"device-code","verificationUri":"https://github.com/login/device","userCode":"ABCD-EFGH","expiresAt":"2030-01-01T00:00:00+00:00"}"""));
        var models = new ModelApiClient(new HttpClient(handler) { BaseAddress = new Uri("http://api") }, new HttpContextAccessor());

        var result = await models.StartOAuthAsync("github-copilot", "Work Copilot", "gpt-6", TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(loginId, result.Session?.LoginId);
        Assert.Equal("device-code", result.Session?.Mode);
        var call = Assert.Single(handler.Calls);
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal("/api/model-connections/oauth/start", call.Path);
        var body = Autobots.Serialization.Json.Parse(call.Body);
        Assert.Equal("github-copilot", (string?)body["provider"]);
        Assert.Equal("Work Copilot", (string?)body["name"]);
        Assert.Equal("gpt-6", (string?)body["defaultModelId"]);
        Assert.DoesNotContain("access_token", call.Body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_bot_save_sends_back_the_model_fields_that_the_form_does_not_show()
    {
        var botId = Guid.NewGuid();
        var connectionId = Guid.NewGuid();
        var handler = new FakeHandler((request, _) => request.Method == HttpMethod.Get
            ? Json($$"""{"id":"{{botId}}","name":"Old","description":"","instructions":"","color":"blue","modelConnectionId":"{{connectionId}}","modelId":"m1","thinkingLevel":"high","computerId":null}""")
            : Json($$"""{"id":"{{botId}}","name":"New","description":"","instructions":"","color":"blue"}"""));
        var client = new BotApiClient(new HttpClient(handler) { BaseAddress = new Uri("http://api") }, new HttpContextAccessor());

        var result = await client.UpdateAsync(Guid.NewGuid(), botId, new BotInput("New", "", "", "blue"), TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        var put = Assert.Single(handler.Calls, c => c.Method == HttpMethod.Put);
        var sent = Autobots.Serialization.Json.Parse(put.Body);
        Assert.Equal("New", (string?)sent["name"]);
        Assert.Equal(connectionId.ToString(), (string?)sent["modelConnectionId"]);
        Assert.Equal("m1", (string?)sent["modelId"]);
        Assert.Equal("high", (string?)sent["thinkingLevel"]);
    }

    [System.Text.RegularExpressions.GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial System.Text.RegularExpressions.Regex TokenPattern();

    private static async Task<HttpResponseMessage> PostFormAsync(HttpClient client, string tokenPage, string path, Dictionary<string, string> fields)
    {
        using var page = await client.GetAsync(tokenPage, TestContext.Current.CancellationToken);
        var html = await page.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        fields["__RequestVerificationToken"] = TokenPattern().Match(html).Groups[1].Value;
        var cookie = page.Headers.GetValues("Set-Cookie").First(c => c.Contains(".AspNetCore.Antiforgery", StringComparison.Ordinal)).Split(';')[0];
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(fields) };
        request.Headers.Add("Cookie", cookie);
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}
