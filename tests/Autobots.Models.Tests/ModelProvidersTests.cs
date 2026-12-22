using System.Net;
using System.Text;

namespace Autobots.Models.Tests;

public sealed class ModelProvidersTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(send(request));
    }

    private static readonly ModelProviders Providers = new([new ClaudeSubscriptionProvider(), new CopilotSubscriptionProvider(), new OpenAiCompatibleProvider()]);

    [Fact]
    public void List_gives_the_three_providers_in_registration_order()
    {
        Assert.Equal(
            [SubscriptionOAuth.Claude, SubscriptionOAuth.Copilot, OpenAiCompatibleProvider.Kind],
            Providers.List().Select(p => p.Id));
    }

    [Fact]
    public void Find_returns_null_for_removed_and_unknown_kinds()
    {
        Assert.Null(Providers.Find("openrouter"));
        Assert.Null(Providers.Find("anthropic"));
        Assert.Null(Providers.Find(null));
        Assert.NotNull(Providers.Find(SubscriptionOAuth.Claude));
        Assert.NotNull(Providers.Find(SubscriptionOAuth.Copilot));
        Assert.NotNull(Providers.Find(OpenAiCompatibleProvider.Kind));
    }

    [Fact]
    public async Task The_openai_protocol_lists_models_from_the_models_endpoint()
    {
        HttpRequestMessage? seen = null;
        using var http = new HttpClient(new Handler(r => { seen = r; return Json("""{"data":[{"id":"a"},{"id":"b"}]}"""); }));

        var models = await new OpenAiCompatibleProvider().ListModelsAsync(new("http://host/v1/", "key"), http, CancellationToken.None);

        Assert.Equal(["a", "b"], models);
        Assert.Equal("http://host/v1/models", seen!.RequestUri!.ToString());
        Assert.Equal("Bearer key", seen.Headers.Authorization!.ToString());
    }

    [Fact]
    public async Task The_claude_subscription_lists_models_with_a_bearer_token_and_no_api_key_header()
    {
        HttpRequestMessage? seen = null;
        using var http = new HttpClient(new Handler(r => { seen = r; return Json("""{"data":[{"id":"claude-x"}]}"""); }));

        var models = await new ClaudeSubscriptionProvider().ListModelsAsync(new(null, "test-token"), http, CancellationToken.None);

        Assert.Equal(["claude-x"], models);
        Assert.StartsWith("https://api.anthropic.com/v1/models", seen!.RequestUri!.ToString(), StringComparison.Ordinal);
        Assert.Equal("Bearer test-token", seen.Headers.Authorization!.ToString());
        Assert.False(seen.Headers.Contains("x-api-key"));
    }

    private static HttpResponseMessage Json(string value) =>
        new(HttpStatusCode.OK) { Content = new StringContent(value, Encoding.UTF8, "application/json") };
}
