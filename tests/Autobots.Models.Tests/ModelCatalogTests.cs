using System.Net;
using System.Text;

namespace Autobots.Models.Tests;

public sealed class ModelCatalogTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(send(request));
    }

    private static readonly ModelProviders Providers = new([new OpenAiCompatibleProvider(), new AnthropicProvider()]);

    [Fact]
    public void A_catalog_row_uses_the_openai_protocol_and_its_own_address()
    {
        Assert.IsType<OpenAiCompatibleProvider>(Providers.Find("openrouter"));
        Assert.Equal("https://openrouter.ai/api/v1", Providers.Describe("openrouter")!.DefaultBaseUrl);
        Assert.False(Providers.Describe("openrouter")!.BaseUrlRequired);
        Assert.True(Providers.Describe("ollama")!.BaseUrlRequired);
        Assert.Null(Providers.Find("not-a-provider"));
    }

    [Fact]
    public void Popular_providers_come_first_and_the_rest_by_label()
    {
        var ids = Providers.List().Select(p => p.Id).ToList();

        Assert.Equal(["anthropic", "openai", "openrouter", "google"], ids.Take(4));
        var rest = Providers.List().Skip(4).Select(p => p.Label).ToList();
        Assert.Equal([.. rest.OrderBy(l => l, StringComparer.OrdinalIgnoreCase)], rest);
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
    public async Task The_anthropic_protocol_sends_a_console_key_as_x_api_key_and_a_sign_in_token_as_bearer()
    {
        List<HttpRequestMessage> seen = [];
        using var http = new HttpClient(new Handler(r => { seen.Add(r); return Json("""{"data":[{"id":"claude-x"}]}"""); }));
        var provider = new AnthropicProvider();

        await provider.ListModelsAsync(new(null, "sk-ant-api03-k"), http, CancellationToken.None);
        await provider.ListModelsAsync(new(null, "sk-ant-oat01-t"), http, CancellationToken.None);

        Assert.Equal("sk-ant-api03-k", seen[0].Headers.GetValues("x-api-key").Single());
        Assert.StartsWith("https://api.anthropic.com/v1/models", seen[0].RequestUri!.ToString(), StringComparison.Ordinal);
        Assert.Equal("Bearer sk-ant-oat01-t", seen[1].Headers.Authorization!.ToString());
        Assert.False(seen[1].Headers.Contains("x-api-key"));
    }

    private static HttpResponseMessage Json(string value) =>
        new(HttpStatusCode.OK) { Content = new StringContent(value, Encoding.UTF8, "application/json") };
}
