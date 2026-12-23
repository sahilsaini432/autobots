using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using Anthropic;
using Microsoft.Extensions.AI;

namespace Autobots.Models;

public sealed class ClaudeSubscriptionProvider : IModelProvider
{
    public ModelProviderInfo Info { get; } = new(SubscriptionOAuth.Claude, SubscriptionOAuth.ClaudeLabel, false, SignIn: new("auth-url", "Sign in with Claude", SubscriptionOAuth.ClaudeLabel));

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
    // The endpoint choice per (base URL, model id), filled by ListModelsAsync.
    private readonly ConcurrentDictionary<(string? BaseUrl, string ModelId), bool> _usesResponses = new();

    public ModelProviderInfo Info { get; } = new(SubscriptionOAuth.Copilot, SubscriptionOAuth.CopilotLabel, false, SignIn: new("device-code", "Sign in with GitHub Copilot", "Copilot", EnterpriseDomain: true));

    public IChatClient CreateClient(ModelEndpoint endpoint, string modelId, HttpClient http) =>
        new CopilotChatClient(ct => UsesResponsesAsync(endpoint, modelId, http, ct), endpoint, modelId, SubscriptionHttp.Create(http, claude: false));

    public async Task<IReadOnlyList<string>> ListModelsAsync(ModelEndpoint endpoint, HttpClient http, CancellationToken ct)
    {
        var items = await ModelList.FetchItemsAsync(SubscriptionHttp.Create(http, claude: false), $"{endpoint.BaseUrl!.TrimEnd('/')}/models",
            string.IsNullOrEmpty(endpoint.ApiKey) ? [] : [("Authorization", $"Bearer {endpoint.ApiKey}")], ct);
        var models = CopilotModels.Parse(items);
        foreach (var model in models)
        {
            _usesResponses[(endpoint.BaseUrl, model.Id)] = model.UsesResponses;
        }

        return [.. models.Select(model => model.Id)];
    }

    private async Task<bool> UsesResponsesAsync(ModelEndpoint endpoint, string modelId, HttpClient http, CancellationToken ct)
    {
        var key = (endpoint.BaseUrl, modelId);
        if (_usesResponses.TryGetValue(key, out var usesResponses))
        {
            return usesResponses;
        }

        try
        {
            await ListModelsAsync(endpoint, http, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return false;
        }

        // A model the list does not contain falls back to /chat/completions and stays unstored.
        return _usesResponses.GetValueOrDefault(key);
    }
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
                var input = json?["input"];
                // A string input is one user message. An item without a role, such as a function_call_output, is an agent turn.
                var lastItem = (messages ?? input as JsonArray)?.LastOrDefault();
                request.Headers.TryAddWithoutValidation("X-Initiator", (input is JsonValue || lastItem?["role"]?.GetValue<string>() == "user") ? "user" : "agent");
                if (messages is not null && messages.Any(message => message?["content"] is JsonArray content
                    && content.Any(part => part?["type"]?.GetValue<string>() is "image_url" or "image"))
                    || input is JsonArray inputItems && inputItems.Any(item =>
                        (item?["content"] as JsonArray ?? item?["output"] as JsonArray) is JsonArray parts
                        && parts.Any(part => part?["type"]?.GetValue<string>() == "input_image")))
                {
                    request.Headers.TryAddWithoutValidation("Copilot-Vision-Request", "true");
                }

                if (input is not null)
                {
                    // Our database holds the history, so the server must not store it.
                    // The reply then carries the reasoning, so the next request can send it back.
                    json!["store"] = false;
                    if (json!["include"] is not JsonArray include)
                    {
                        include = [];
                        json!["include"] = include;
                    }
                    if (!include.Any(item => item is JsonValue value && value.GetValue<string>() == "reasoning.encrypted_content"))
                    {
                        include.Add("reasoning.encrypted_content");
                    }
                    request.Content = new StringContent(json!.ToJsonString(), Encoding.UTF8, "application/json");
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
