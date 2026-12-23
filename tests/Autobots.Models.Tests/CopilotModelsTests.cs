using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Autobots.Models.Tests;

public sealed class CopilotModelsTests
{
    private const string BaseUrl = "https://api.individual.githubcopilot.com";

    // The smallest reply of /responses that the SDK accepts.
    private const string ResponsesOk = """
        {"id":"resp_1","object":"response","created_at":1,"status":"completed","model":"m","output":[{"type":"message","id":"msg_1","status":"completed","role":"assistant","content":[{"type":"output_text","text":"OK","annotations":[]}]}],"usage":{"input_tokens":1,"output_tokens":1,"total_tokens":2}}
        """;

    // A first reply with a reasoning item and a function call.
    private const string ResponsesWithReasoning = """
        {"id":"resp_1","object":"response","created_at":1,"status":"completed","model":"m","output":[{"type":"reasoning","id":"rs_1","summary":[],"encrypted_content":"cipher"},{"type":"function_call","id":"fc_1","call_id":"call_1","name":"look","arguments":"{}","status":"completed"}],"usage":{"input_tokens":1,"output_tokens":1,"total_tokens":2}}
        """;

    private const string ChatOk = """
        {"id":"c1","object":"chat.completion","created":1,"model":"m","choices":[{"index":0,"finish_reason":"stop","message":{"role":"assistant","content":"OK"}}],"usage":{"prompt_tokens":1,"completion_tokens":1,"total_tokens":2}}
        """;

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => send(request, ct);
    }

    private static HttpResponseMessage Json(string value) =>
        new(HttpStatusCode.OK) { Content = new StringContent(value, Encoding.UTF8, "application/json") };

    private static Handler ModelsHandler(params string[] entries) => new((request, _) =>
    {
        Assert.Equal("/models", request.RequestUri!.AbsolutePath);
        return Task.FromResult(Json($$"""{"data":[{{string.Join(",", entries)}}]}"""));
    });

    private static async Task<IReadOnlyList<string>> ListAsync(HttpMessageHandler handler)
    {
        using var http = new HttpClient(handler, disposeHandler: false);
        return await new CopilotSubscriptionProvider().ListModelsAsync(new(BaseUrl, "test-token"), http, CancellationToken.None);
    }

    [Fact]
    public async Task The_list_keeps_models_a_person_can_use()
    {
        var models = await ListAsync(ModelsHandler(
            """{"id":"plain"}""",
            """{"id":"cap","capabilities":{"type":"chat"}}""",
            """{"id":"picker","model_picker_enabled":true}""",
            """{"id":"policy","policy":{"state":"enabled"}}""",
            """{"id":"policy-no-state","policy":{}}""",
            """{"id":"both","supported_endpoints":["/chat/completions","/responses"]}"""));

        Assert.Equal(["plain", "cap", "picker", "policy", "policy-no-state", "both"], models);
    }

    [Fact]
    public async Task The_list_drops_models_a_person_cannot_use()
    {
        var models = await ListAsync(ModelsHandler(
            """{"id":""}""",
            """{"model":"no-id"}""",
            """{"id":42}""",
            """{"id":"cap","capabilities":{"type":"embeddings"}}""",
            """{"id":"picker","model_picker_enabled":false}""",
            """{"id":"policy","policy":{"state":"disabled"}}""",
            """{"id":"endpoints","supported_endpoints":["/embeddings"]}""",
            """{"id":"keep","supported_endpoints":["/responses"]}"""));

        Assert.Equal(["keep"], models);
    }

    [Fact]
    public async Task The_list_keeps_the_first_of_duplicate_ids()
    {
        // The first entry claims the id, so a usable duplicate does not bring it back.
        var models = await ListAsync(ModelsHandler(
            """{"id":"m","model_picker_enabled":false}""",
            """{"id":"m"}""",
            """{"id":"n"}""",
            """{"id":"n","supported_endpoints":["/responses"]}"""));

        Assert.Equal(["n"], models);
    }

    [Fact]
    public async Task Fields_with_a_wrong_json_type_read_as_absent()
    {
        var models = await ListAsync(ModelsHandler(
            """{"id":"caps","capabilities":5}""",
            """{"id":"cap-type","capabilities":{"type":5}}""",
            """{"id":"picker","model_picker_enabled":"yes"}""",
            """{"id":"policy","policy":"disabled"}""",
            """{"id":"endpoints","supported_endpoints":"no"}""",
            "42"));

        Assert.Equal(["caps", "cap-type", "picker", "policy", "endpoints"], models);
    }

    [Fact]
    public async Task A_model_with_only_responses_sends_its_chat_to_responses()
    {
        var paths = new List<string>();
        var handler = new Handler(async (request, ct) =>
        {
            paths.Add(request.RequestUri!.AbsolutePath);
            if (request.Method == HttpMethod.Get)
            {
                return Json("""{"data":[{"id":"m","supported_endpoints":["/responses"]}]}""");
            }

            Assert.Equal("/responses", request.RequestUri!.AbsolutePath);
            Assert.Equal("user", request.Headers.GetValues("X-Initiator").Single());
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Assert.False(body.RootElement.GetProperty("store").GetBoolean());
            Assert.Equal(["reasoning.encrypted_content"], body.RootElement.GetProperty("include").EnumerateArray()
                .Select(item => item.GetString()).ToArray());
            return Json(ResponsesOk);
        });

        using var http = new HttpClient(handler, disposeHandler: false);
        using var client = new CopilotSubscriptionProvider().CreateClient(new(BaseUrl, "test-token"), "m", http);
        var reply = await client.GetResponseAsync("Reply with OK.", null, default);

        Assert.Equal("OK", reply.Text);
        Assert.Equal(["/models", "/responses"], paths);
    }

    [Fact]
    public async Task A_reasoning_item_goes_back_with_its_encrypted_content()
    {
        var posts = 0;
        var secondInput = string.Empty;
        var handler = new Handler(async (request, ct) =>
        {
            if (request.Method == HttpMethod.Get)
            {
                return Json("""{"data":[{"id":"m","supported_endpoints":["/responses"]}]}""");
            }

            Assert.Equal("/responses", request.RequestUri!.AbsolutePath);
            posts++;
            if (posts == 1)
            {
                return Json(ResponsesWithReasoning);
            }

            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            secondInput = body.RootElement.GetProperty("input").GetRawText();
            return Json(ResponsesOk);
        });

        using var http = new HttpClient(handler, disposeHandler: false);
        using var client = new CopilotSubscriptionProvider().CreateClient(new(BaseUrl, "test-token"), "m", http);
        var reply = await client.GetResponseAsync("First.", null, default);

        // The computer-use loop sends the assistant contents and the tool result back.
        List<ChatMessage> messages =
        [
            new(ChatRole.User, "First."),
            new(ChatRole.Assistant, [.. reply.Messages.SelectMany(m => m.Contents)]),
            new(ChatRole.Tool, [new FunctionResultContent("call_1", "done")]),
        ];
        await client.GetResponseAsync(messages, null, default);

        using var input = JsonDocument.Parse(secondInput);
        var items = input.RootElement.EnumerateArray().ToList();
        Assert.Contains(items, item => item.GetProperty("type").GetString() == "reasoning"
            && item.GetProperty("encrypted_content").GetString() == "cipher");
        Assert.Contains(items, item => item.GetProperty("type").GetString() == "function_call_output"
            && item.GetProperty("call_id").GetString() == "call_1");
    }

    [Fact]
    public async Task A_model_with_chat_completions_sends_its_chat_to_chat_completions()
    {
        var handler = new Handler((request, ct) =>
        {
            if (request.Method == HttpMethod.Get)
            {
                // Both endpoints: /chat/completions wins, so the chat stays on that protocol.
                return Task.FromResult(Json("""{"data":[{"id":"m","supported_endpoints":["/responses","/chat/completions"]}]}"""));
            }

            Assert.Equal("/chat/completions", request.RequestUri!.AbsolutePath);
            return Task.FromResult(Json(ChatOk));
        });

        using var http = new HttpClient(handler, disposeHandler: false);
        using var client = new CopilotSubscriptionProvider().CreateClient(new(BaseUrl, "test-token"), "m", http);
        var reply = await client.GetResponseAsync("Reply with OK.", null, default);

        Assert.Equal("OK", reply.Text);
    }

    [Fact]
    public async Task When_the_model_list_fails_the_chat_goes_to_chat_completions()
    {
        var handler = new Handler((request, _) =>
        {
            if (request.Method == HttpMethod.Get)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
                {
                    Content = new StringContent("boom", Encoding.UTF8, "application/json"),
                });
            }

            Assert.Equal("/chat/completions", request.RequestUri!.AbsolutePath);
            return Task.FromResult(Json(ChatOk));
        });

        using var http = new HttpClient(handler, disposeHandler: false);
        using var client = new CopilotSubscriptionProvider().CreateClient(new(BaseUrl, "test-token"), "m", http);
        var reply = await client.GetResponseAsync("Reply with OK.", null, default);

        Assert.Equal("OK", reply.Text);
    }

    [Fact]
    public async Task Two_chats_load_the_model_list_only_one_time()
    {
        var modelListCalls = 0;
        var handler = new Handler((request, _) =>
        {
            if (request.Method == HttpMethod.Get)
            {
                modelListCalls++;
                return Task.FromResult(Json("""{"data":[{"id":"m","supported_endpoints":["/chat/completions"]}]}"""));
            }

            Assert.Equal("/chat/completions", request.RequestUri!.AbsolutePath);
            return Task.FromResult(Json(ChatOk));
        });

        using var http = new HttpClient(handler, disposeHandler: false);
        using var client = new CopilotSubscriptionProvider().CreateClient(new(BaseUrl, "test-token"), "m", http);
        await client.GetResponseAsync("Reply with OK.", null, default);
        await client.GetResponseAsync("Reply with OK.", null, default);

        Assert.Equal(1, modelListCalls);
    }
}
