using System.Net;
using System.Text;

namespace Autobots.Models.Tests;

public sealed class ConnectionTesterTests
{
    private const string Key = "sk-secret-test-key";

    private const string OpenAiOk = """
        {"id":"c1","object":"chat.completion","created":1,"model":"m","choices":[{"index":0,"finish_reason":"stop","message":{"role":"assistant","content":"OK"}}],"usage":{"prompt_tokens":1,"completion_tokens":1,"total_tokens":2}}
        """;

    private const string AnthropicOk = """
        {"id":"msg_1","type":"message","role":"assistant","model":"m","content":[{"type":"text","text":"OK"}],"stop_reason":"end_turn","stop_sequence":null,"usage":{"input_tokens":1,"output_tokens":1}}
        """;

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }

    private sealed class FakeFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static ConnectionTester Tester(FakeHandler handler) =>
        new(new ModelProviders([new OpenAiCompatibleProvider(), new ClaudeSubscriptionProvider()]), new FakeFactory(handler));

    [Fact]
    public async Task An_OpenAI_compatible_server_that_answers_passes()
    {
        var handler = new FakeHandler(_ => Json(HttpStatusCode.OK, OpenAiOk));

        var result = await Tester(handler).TestAsync(OpenAiCompatibleProvider.Kind, new("http://ollama.test/v1", null), "llama3", default);

        Assert.True(result.Ok, result.Message);
        Assert.Equal("http://ollama.test/v1/chat/completions", handler.Requests[0].RequestUri!.ToString());
    }

    [Fact]
    public async Task A_Claude_subscription_token_that_works_passes()
    {
        var handler = new FakeHandler(_ => Json(HttpStatusCode.OK, AnthropicOk));

        var result = await Tester(handler).TestAsync(SubscriptionOAuth.Claude, new(null, Key), "claude-test", default);

        Assert.True(result.Ok, result.Message);
        Assert.Equal($"Bearer {Key}", handler.Requests[0].Headers.Authorization?.ToString());
    }

    [Theory]
    [InlineData(OpenAiCompatibleProvider.Kind, "https://api.openai.test/v1")]
    [InlineData(SubscriptionOAuth.Claude, null)]
    public async Task A_wrong_key_gives_a_clear_error_that_does_not_repeat_the_key(string kind, string? baseUrl)
    {
        var handler = new FakeHandler(_ => Json(HttpStatusCode.Unauthorized, """{"error":{"message":"Incorrect API key sk-secret-test-key","type":"authentication_error"},"type":"error"}"""));

        var result = await Tester(handler).TestAsync(kind, new(baseUrl, Key), "m", default);

        Assert.False(result.Ok);
        Assert.Equal("The provider rejected the API key.", result.Message);
        Assert.DoesNotContain(Key, result.Message);
    }

    [Theory]
    [InlineData(OpenAiCompatibleProvider.Kind, "http://ollama.test:11434/v1")]
    [InlineData(SubscriptionOAuth.Claude, null)]
    public async Task An_unreachable_server_gives_a_clear_error(string kind, string? baseUrl)
    {
        var handler = new FakeHandler(_ => throw new HttpRequestException("connection refused"));

        var result = await Tester(handler).TestAsync(kind, new(baseUrl, Key), "m", default);

        Assert.False(result.Ok);
        Assert.StartsWith("Cannot reach", result.Message);
    }

    [Fact]
    public async Task A_missing_model_is_refused_before_any_request()
    {
        var handler = new FakeHandler(_ => Json(HttpStatusCode.OK, OpenAiOk));

        var result = await Tester(handler).TestAsync(SubscriptionOAuth.Claude, new(null, Key), " ", default);

        Assert.False(result.Ok);
        Assert.Empty(handler.Requests);
    }
}
