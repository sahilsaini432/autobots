using System.Net;
using System.Text;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Autobots.Web.Tests;

public sealed class ModelPagesTests
{
    private sealed class FakeModels : IModelApiClient
    {
        public IReadOnlyList<ModelConnectionInfo> Connections { get; set; } = [];

        public Task<IReadOnlyList<ProviderInfo>> ProvidersAsync(CancellationToken c) =>
            Task.FromResult<IReadOnlyList<ProviderInfo>>(
            [
                new("anthropic", "Anthropic", false, null, []),
                new("anthropic-subscription", "Claude Pro/Max", false, null, []),
                new("github-copilot", "GitHub Copilot", false, null, []),
                new(
                    "openai-compatible",
                    "OpenAI compatible",
                    true,
                    "https://api.openai.com/v1",
                    [
                        new ProviderPreset("OpenAI", "https://api.openai.com/v1", true),
                        new ProviderPreset("OpenRouter", "https://openrouter.ai/api/v1", true),
                        new ProviderPreset("Ollama", "http://localhost:11434/v1", false),
                        new ProviderPreset("vLLM", "http://localhost:8000/v1", false),
                    ]),
            ]);

        public Task<IReadOnlyList<ModelConnectionInfo>> ConnectionsAsync(CancellationToken c) => Task.FromResult(Connections);

        public Task<ModelWriteResult> CreateConnectionAsync(ConnectionInput input, CancellationToken c) => Task.FromResult(new ModelWriteResult(true, null));

        public Task<ModelOAuthStartResult> StartOAuthAsync(string provider, string name, string? defaultModelId, CancellationToken c) =>
            Task.FromResult(new ModelOAuthStartResult(false, null, "Not configured."));

        public Task<ModelOAuthStatusResult> OAuthStatusAsync(Guid loginId, CancellationToken c) =>
            Task.FromResult(new ModelOAuthStatusResult(false, null, "Not configured."));

        public Task<ModelOAuthCompleteResult> CompleteOAuthAsync(Guid loginId, string code, CancellationToken c) =>
            Task.FromResult(new ModelOAuthCompleteResult(false, null, "Not configured."));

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

    [Fact]
    public async Task The_models_page_shows_labels_and_never_a_connection_id_or_key()
    {
        var connection = new ModelConnectionInfo(Guid.NewGuid(), "My Claude", "anthropic", null, "m", true);
        var api = new FakeApiClient { Me = new AccountInfo(Guid.NewGuid(), "a@example.com", "Ada") };
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.AddShellFakes();
                services.AddScoped<IApiClient>(_ => api);
                services.AddScoped<IModelApiClient>(_ => new FakeModels { Connections = [connection] });
            }));
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

        using var response = await client.GetAsync("/settings/models", TestContext.Current.CancellationToken);

        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("My Claude", body, StringComparison.Ordinal);
        Assert.Contains("Test", body, StringComparison.Ordinal);
        Assert.Contains("Anthropic", body, StringComparison.Ordinal);
        Assert.Contains("Claude Pro/Max", body, StringComparison.Ordinal);
        Assert.Contains("GitHub Copilot", body, StringComparison.Ordinal);
        Assert.Contains("OpenAI compatible (OpenAI, OpenRouter, Ollama, vLLM)", body, StringComparison.Ordinal);
        Assert.Contains("https://api.openai.com/v1", body, StringComparison.Ordinal);
        Assert.Contains("data-api-key-required=\"true\"", body, StringComparison.Ordinal);
        Assert.Contains("data-api-key-required=\"false\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain($">{connection.Id}<", body, StringComparison.Ordinal);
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

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}
