using System.Text;
using System.Text.Json.Nodes;
using Anthropic;
using Microsoft.Extensions.AI;

namespace Autobots.Models;

public sealed class ClaudeSubscriptionProvider : IModelProvider
{
    public ModelProviderInfo Info { get; } = new(SubscriptionOAuth.Claude, "Claude Pro/Max", false, SignIn: new("auth-url", "Sign in with Claude", "Claude Pro/Max"));

    // A subscription has its own fixed address, so the endpoint carries only the token.
    public IChatClient CreateClient(ModelEndpoint endpoint, string modelId, HttpClient http) =>
        new AnthropicClient { ApiKey = endpoint.ApiKey, HttpClient = SubscriptionHttp.Create(http, claude: true), MaxRetries = 0 }.AsIChatClient(modelId);

    public Task<IReadOnlyList<string>> ListModelsAsync(ModelEndpoint endpoint, HttpClient http, CancellationToken ct) =>
        ModelList.FetchAsync(http, "https://api.anthropic.com/v1/models?limit=1000",
        [
            ("Authorization", $"Bearer {endpoint.ApiKey}"),
            ("anthropic-version", "2023-06-01"),
            ("anthropic-beta", "oauth-2025-04-20"),
        ], ct);
}

public sealed class CopilotSubscriptionProvider : IModelProvider
{
    public ModelProviderInfo Info { get; } = new(SubscriptionOAuth.Copilot, "GitHub Copilot", false, SignIn: new("device-code", "Sign in with GitHub Copilot", "Copilot", EnterpriseDomain: true));

    public IChatClient CreateClient(ModelEndpoint endpoint, string modelId, HttpClient http) =>
        new OpenAiCompatibleProvider().CreateClient(endpoint, modelId, SubscriptionHttp.Create(http, claude: false));

    public Task<IReadOnlyList<string>> ListModelsAsync(ModelEndpoint endpoint, HttpClient http, CancellationToken ct) =>
        new OpenAiCompatibleProvider().ListModelsAsync(endpoint, SubscriptionHttp.Create(http, claude: false), ct);
}

internal static class SubscriptionHttp
{
    public static HttpClient Create(HttpClient inner, bool claude) => new(new Handler(inner, claude));

    private sealed class Handler(HttpClient inner, bool claude) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (claude)
            {
                request.Headers.TryAddWithoutValidation("anthropic-beta", "claude-code-20250219,oauth-2025-04-20");
                request.Headers.TryAddWithoutValidation("x-app", "cli");
                request.Headers.TryAddWithoutValidation("user-agent", "claude-cli/2.1.322");
                if (request.Content is not null)
                {
                    var json = JsonNode.Parse(await request.Content.ReadAsStringAsync(cancellationToken))!.AsObject();
                    var system = json["system"]?.DeepClone();
                    var blocks = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = SubscriptionPrompt.ClaudeIdentity });
                    if (system is JsonArray array)
                    {
                        foreach (var item in array)
                        {
                            blocks.Add(item?.DeepClone());
                        }
                    }
                    else if (system is not null)
                    {
                        blocks.Add(new JsonObject { ["type"] = "text", ["text"] = system.GetValue<string>() });
                    }

                    json["system"] = blocks;
                    request.Content = new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json");
                }
            }
            else
            {
                SubscriptionOAuth.AddCopilotHeaders(request);
                request.Headers.TryAddWithoutValidation("Openai-Intent", "conversation-edits");
                request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2026-06-01");
                var json = request.Content is null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(cancellationToken));
                var messages = json?["messages"] as JsonArray;
                var lastRole = messages?.LastOrDefault()?["role"]?.GetValue<string>();
                request.Headers.TryAddWithoutValidation("X-Initiator", lastRole == "user" ? "user" : "agent");
                if (messages is not null && messages.Any(message => message?["content"] is JsonArray content
                    && content.Any(item => item?["type"]?.GetValue<string>() is "image_url" or "image")))
                {
                    request.Headers.TryAddWithoutValidation("Copilot-Vision-Request", "true");
                }
            }

            using var forwarded = new HttpRequestMessage(request.Method, request.RequestUri)
            {
                Version = request.Version,
                VersionPolicy = request.VersionPolicy,
                Content = request.Content,
            };
            foreach (var header in request.Headers)
            {
                forwarded.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            return await inner.SendAsync(forwarded, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
    }
}
