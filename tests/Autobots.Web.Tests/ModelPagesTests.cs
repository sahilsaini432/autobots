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
        var connection = new ModelConnectionInfo(Guid.NewGuid(), "My Claude", "anthropic-subscription", null, "m", true);
        using var factory = Factory(new FakeModels { Connections = [connection] });

        using var response = await Client(factory).GetAsync("/settings/models", TestContext.Current.CancellationToken);

        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("My Claude", body, StringComparison.Ordinal);
        Assert.Contains($"href=\"/settings/models/connections/{connection.Id}\"", body, StringComparison.Ordinal);
        Assert.Contains("Main model", body, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"/settings/models/new/anthropic-subscription\"", body, StringComparison.Ordinal);
        Assert.Contains("href=\"/settings/models/new/github-copilot\"", body, StringComparison.Ordinal);
        Assert.Contains("href=\"/settings/models/new/openai-compatible\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain($">{connection.Id}<", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_person_with_a_server_connection_can_connect_one_more()
    {
        var connection = new ModelConnectionInfo(Guid.NewGuid(), "Local", "openai-compatible", "http://host/v1", "m", false);
        using var factory = Factory(new FakeModels { Connections = [connection] });

        using var response = await Client(factory).GetAsync("/settings/models", TestContext.Current.CancellationToken);

        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("href=\"/settings/models/new/openai-compatible\"", body, StringComparison.Ordinal);
        Assert.Contains("data-value=\"new:openai-compatible\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_provider_page_offers_a_sign_in_or_a_key_form_by_what_the_provider_supports()
    {
        using var factory = Factory(new FakeModels());
        var client = Client(factory);

        var copilot = await (await client.GetAsync("/settings/models/new/github-copilot", TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("Sign in with GitHub Copilot", copilot, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"apiKey\"", copilot, StringComparison.Ordinal);
        Assert.Contains("name=\"enterpriseDomain\"", copilot, StringComparison.Ordinal);

        var claude = await (await client.GetAsync("/settings/models/new/anthropic-subscription", TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("Sign in with Claude", claude, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"enterpriseDomain\"", claude, StringComparison.Ordinal);

        var address = await (await client.GetAsync("/settings/models/new/openai-compatible", TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("name=\"baseUrl\"", address, StringComparison.Ordinal);
        Assert.Contains("name=\"apiKey\"", address, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"name\"", address, StringComparison.Ordinal);

        using var missing = await client.GetAsync("/settings/models/new/nothing", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task A_connection_page_confirms_a_disconnect_and_a_rename_keeps_the_address()
    {
        var connection = new ModelConnectionInfo(Guid.NewGuid(), "Local", "openai-compatible", "http://host/v1", "m", false);
        var fake = new FakeModels { Connections = [connection] };
        using var factory = Factory(fake);
        var client = Client(factory);

        var page = await (await client.GetAsync($"/settings/models/connections/{connection.Id}", TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("This removes the connection from every space.", page, StringComparison.Ordinal);

        using var saved = await PostFormAsync(client, $"/settings/models/connections/{connection.Id}", $"/settings/models/connections/{connection.Id}/update",
            new() { ["name"] = "Renamed", ["defaultModelId"] = "m", ["baseUrl"] = "http://host/v1" });
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal([$"update {connection.Id} Renamed http://host/v1 "], fake.Calls);
    }

    [Fact]
    public async Task A_create_redirects_to_the_page_of_the_new_connection()
    {
        var fake = new FakeModels();
        using var factory = Factory(fake);
        var client = Client(factory);

        using var saved = await PostFormAsync(client, "/settings/models/new/openai-compatible", "/settings/models/connections",
            new() { ["kind"] = "openai-compatible", ["baseUrl"] = "https://api.example.com/v1", ["apiKey"] = "key" });

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal($"/settings/models/connections/{fake.CreatedConnectionId}", saved.Headers.Location!.ToString());
        Assert.Contains("create openai-compatible https://api.example.com/v1", fake.Calls);
    }

    [Fact]
    public async Task The_connection_page_lists_the_models_and_shows_the_address_only_for_an_address_provider()
    {
        var address = new ModelConnectionInfo(Guid.NewGuid(), "api.example.com", "openai-compatible", "https://api.example.com/v1", null, false);
        var signIn = new ModelConnectionInfo(Guid.NewGuid(), "Claude Pro/Max", "anthropic-subscription", null, null, true);
        using var factory = Factory(new FakeModels { Connections = [address, signIn] });
        var client = Client(factory);

        var page = await (await client.GetAsync($"/settings/models/connections/{address.Id}", TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains($"data-model-list=\"/settings/models/connections/{address.Id}/models\"", page, StringComparison.Ordinal);
        Assert.Contains("name=\"baseUrl\"", page, StringComparison.Ordinal);
        Assert.Contains("name=\"apiKey\"", page, StringComparison.Ordinal);

        var sign = await (await client.GetAsync($"/settings/models/connections/{signIn.Id}", TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("name=\"baseUrl\"", sign, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_update_of_an_address_connection_sends_the_new_address_and_key()
    {
        var connection = new ModelConnectionInfo(Guid.NewGuid(), "api.example.com", "openai-compatible", "https://old.example.com/v1", null, true);
        var fake = new FakeModels { Connections = [connection] };
        using var factory = Factory(fake);
        var client = Client(factory);

        using var saved = await PostFormAsync(client, $"/settings/models/connections/{connection.Id}", $"/settings/models/connections/{connection.Id}/update",
            new() { ["name"] = "api.example.com", ["baseUrl"] = "https://new.example.com/v1", ["apiKey"] = "new-key" });

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal([$"update {connection.Id} api.example.com https://new.example.com/v1 new-key"], fake.Calls);
    }

    [Fact]
    public async Task A_role_save_that_fails_shows_every_choice_again_and_saves_nothing()
    {
        var claude = new ModelConnectionInfo(Guid.NewGuid(), "Claude Pro/Max", "anthropic-subscription", null, null, true);
        var local = new ModelConnectionInfo(Guid.NewGuid(), "Local", "openai-compatible", "http://host/v1", null, false);
        var fake = new FakeModels { Connections = [claude, local] };
        using var factory = Factory(fake);

        using var response = await PostFormAsync(Client(factory), "/settings/models", "/settings/models/roles", new()
        {
            ["scope"] = "account",
            ["connectionIds[main]"] = claude.Id.ToString(),
            ["modelIds[main]"] = "claude-opus-5-5",
            ["connectionIds[approval]"] = local.Id.ToString(),
            ["modelIds[approval]"] = "",
        });

        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Choose a model for each role that has a provider.", body, StringComparison.Ordinal);
        Assert.Contains($"name=\"connectionIds[main]\" value=\"{claude.Id}\"", body, StringComparison.Ordinal);
        Assert.Contains("name=\"modelIds[main]\" value=\"claude-opus-5-5\"", body, StringComparison.Ordinal);
        Assert.Contains($"name=\"connectionIds[approval]\" value=\"{local.Id}\"", body, StringComparison.Ordinal);
        Assert.Empty(fake.Calls);
    }

    [Fact]
    public async Task Subscription_sign_in_starts_through_the_model_api_without_exposing_credentials()
    {
        var loginId = Guid.NewGuid();
        var handler = new FakeHandler((_, _) => Json(
            $$"""{"loginId":"{{loginId}}","provider":"github-copilot","mode":"device-code","verificationUri":"https://github.com/login/device","userCode":"ABCD-EFGH","expiresAt":"2030-01-01T00:00:00+00:00"}"""));
        var models = new ModelApiClient(new HttpClient(handler) { BaseAddress = new Uri("http://api") }, new HttpContextAccessor());

        var result = await models.StartOAuthAsync("github-copilot", "company.ghe.com", TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(loginId, result.Session?.LoginId);
        Assert.Equal("device-code", result.Session?.Mode);
        var call = Assert.Single(handler.Calls);
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal("/api/model-connections/oauth/start", call.Path);
        var body = Autobots.Serialization.Json.Parse(call.Body);
        Assert.Equal("github-copilot", (string?)body["provider"]);
        Assert.Equal("company.ghe.com", (string?)body["enterpriseDomain"]);
        Assert.DoesNotContain("access_token", call.Body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_bot_save_sends_the_model_of_the_input_and_sends_back_the_thinking_level()
    {
        var botId = Guid.NewGuid();
        var currentConnectionId = Guid.NewGuid();
        var inputConnectionId = Guid.NewGuid();
        var handler = new FakeHandler((request, _) => request.Method == HttpMethod.Get
            ? Json($$"""{"id":"{{botId}}","name":"Old","description":"","instructions":"","color":"blue","modelConnectionId":"{{currentConnectionId}}","modelId":"m1","thinkingLevel":"high","computerId":null}""")
            : Json($$"""{"id":"{{botId}}","name":"New","description":"","instructions":"","color":"blue"}"""));
        var client = new BotApiClient(new HttpClient(handler) { BaseAddress = new Uri("http://api") }, new HttpContextAccessor());

        var result = await client.UpdateAsync(Guid.NewGuid(), botId, new BotInput("New", "", "", "blue", ModelConnectionId: inputConnectionId, ModelId: "m2"), TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        var put = Assert.Single(handler.Calls, c => c.Method == HttpMethod.Put);
        var sent = Autobots.Serialization.Json.Parse(put.Body);
        Assert.Equal("New", (string?)sent["name"]);
        Assert.Equal(inputConnectionId.ToString(), (string?)sent["modelConnectionId"]);
        Assert.Equal("m2", (string?)sent["modelId"]);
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
