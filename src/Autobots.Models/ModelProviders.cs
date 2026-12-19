using System.ClientModel;
using System.ClientModel.Primitives;
using Anthropic;
using Microsoft.Extensions.AI;
using OpenAI;

namespace Autobots.Models;

/// <summary>A base URL that the UI offers as a starting point for a provider.</summary>
public sealed record ModelPreset(string Label, string BaseUrl, bool ApiKeyRequired);

/// <summary>How a provider offers a sign-in with a subscription. <paramref name="Mode"/> is <c>auth-url</c> or <c>device-code</c>.</summary>
public sealed record ModelSignInInfo(string Mode, string LoginLabel, string Hint);

/// <summary>What the UI needs to show a provider. The server sends the labels and the defaults.</summary>
/// <param name="BaseUrlRequired">True when the person must give the address. Other providers use <paramref name="DefaultBaseUrl"/>.</param>
/// <param name="Popular">The place in the short list that the UI shows first. Null for the other providers.</param>
/// <param name="RecommendedModel">The model that a new connection selects.</param>
public sealed record ModelProviderInfo(
    string Id,
    string Label,
    bool BaseUrlRequired,
    string? DefaultBaseUrl,
    IReadOnlyList<ModelPreset> Presets,
    int? Popular = null,
    string? RecommendedModel = null,
    ModelSignInInfo? SignIn = null);

public sealed record ModelEndpoint(string? BaseUrl, string? ApiKey);

/// <summary>A protocol that can talk to a model. A provider builds an <see cref="IChatClient"/> and nothing else.</summary>
public interface IModelProvider
{
    ModelProviderInfo Info { get; }

    /// <summary>Builds a client that sends all requests through <paramref name="http"/> and does not retry.</summary>
    IChatClient CreateClient(ModelEndpoint endpoint, string modelId, HttpClient http);

    /// <summary>Asks the server which models it offers. Returns the ids in the order that the server gives them.</summary>
    Task<IReadOnlyList<string>> ListModelsAsync(ModelEndpoint endpoint, HttpClient http, CancellationToken ct);
}

/// <summary>The providers a person can connect: the protocols, the catalog rows on the OpenAI protocol, and the subscription sign-ins.</summary>
public sealed class ModelProviders
{
    private readonly Dictionary<string, IModelProvider> _byId;
    private readonly Dictionary<string, ModelProviderInfo> _infos;

    public ModelProviders(IEnumerable<IModelProvider> providers)
    {
        _byId = providers.ToDictionary(p => p.Info.Id);
        _infos = _byId.Values.ToDictionary(p => p.Info.Id, p => p.Info);
        foreach (var row in ModelCatalog.Rows)
        {
            _infos[row.Id] = new ModelProviderInfo(row.Id, row.Label, row.BaseUrlEditable, row.BaseUrl, [], row.Popular, row.RecommendedModel);
        }
    }

    /// <summary>Popular providers in their order, then the rest by label.</summary>
    public IReadOnlyList<ModelProviderInfo> List() => _infos.Values
        .OrderBy(i => i.Popular ?? int.MaxValue)
        .ThenBy(i => i.Label, StringComparer.OrdinalIgnoreCase)
        .ToList();

    public ModelProviderInfo? Describe(string? kind) => kind is not null && _infos.TryGetValue(kind, out var info) ? info : null;

    /// <summary>Returns the protocol that talks to a provider. A catalog row uses the OpenAI protocol.</summary>
    public IModelProvider? Find(string? kind) =>
        kind is null ? null
        : _byId.TryGetValue(kind, out var provider) ? provider
        : _infos.ContainsKey(kind) ? _byId[OpenAiCompatibleProvider.Kind]
        : null;
}

/// <summary>Any server with the OpenAI chat protocol: OpenAI, Ollama, OpenRouter, vLLM.</summary>
public sealed class OpenAiCompatibleProvider : IModelProvider
{
    public const string Kind = "openai-compatible";

    public ModelProviderInfo Info { get; } = new(
        Kind,
        "OpenAI compatible",
        true,
        "https://api.openai.com/v1",
        [
            new("OpenAI", "https://api.openai.com/v1", true),
            new("OpenRouter", "https://openrouter.ai/api/v1", true),
            new("Ollama", "http://localhost:11434/v1", false),
            new("vLLM", "http://localhost:8000/v1", false),
        ]);

    public IChatClient CreateClient(ModelEndpoint endpoint, string modelId, HttpClient http)
    {
        var options = new OpenAIClientOptions
        {
            Endpoint = new Uri(endpoint.BaseUrl!),
            Transport = new HttpClientPipelineTransport(http),
            RetryPolicy = new ClientRetryPolicy(0),
        };
        // A local server such as Ollama needs no key, but the client needs a value.
        var key = string.IsNullOrEmpty(endpoint.ApiKey) ? "none" : endpoint.ApiKey;
        return new OpenAIClient(new ApiKeyCredential(key), options).GetChatClient(modelId).AsIChatClient();
    }

    public Task<IReadOnlyList<string>> ListModelsAsync(ModelEndpoint endpoint, HttpClient http, CancellationToken ct) =>
        ModelList.FetchAsync(http, $"{endpoint.BaseUrl!.TrimEnd('/')}/models", string.IsNullOrEmpty(endpoint.ApiKey) ? [] : [("Authorization", $"Bearer {endpoint.ApiKey}")], ct);
}

public sealed class AnthropicProvider : IModelProvider
{
    public const string Kind = "anthropic";

    public ModelProviderInfo Info { get; } = new(Kind, "Anthropic", false, null, [], Popular: 1, RecommendedModel: "claude-haiku-5-5");

    public IChatClient CreateClient(ModelEndpoint endpoint, string modelId, HttpClient http)
    {
        IAnthropicClient client = new AnthropicClient { ApiKey = endpoint.ApiKey, HttpClient = http, MaxRetries = 0 };
        // The SDK sends the key as a bearer token. A base URL is only for a gateway in front of Anthropic.
        if (!string.IsNullOrWhiteSpace(endpoint.BaseUrl))
        {
            client = client.WithOptions(o => o with { BaseUrl = endpoint.BaseUrl });
        }

        return client.AsIChatClient(modelId);
    }

    public Task<IReadOnlyList<string>> ListModelsAsync(ModelEndpoint endpoint, HttpClient http, CancellationToken ct)
    {
        var baseUrl = string.IsNullOrWhiteSpace(endpoint.BaseUrl) ? "https://api.anthropic.com" : endpoint.BaseUrl.TrimEnd('/');
        List<(string, string)> headers = [("anthropic-version", "2023-06-01")];
        // A sign-in token is a bearer token. A key from the console goes in x-api-key.
        if (endpoint.ApiKey is { Length: > 0 } key)
        {
            headers.Add(key.StartsWith("sk-ant-oat", StringComparison.Ordinal)
                ? ("Authorization", $"Bearer {key}")
                : ("x-api-key", key));
            if (key.StartsWith("sk-ant-oat", StringComparison.Ordinal))
            {
                headers.Add(("anthropic-beta", "oauth-2025-04-20"));
            }
        }

        return ModelList.FetchAsync(http, $"{baseUrl}/v1/models?limit=1000", headers, ct);
    }
}

/// <summary>Reads the <c>data[].id</c> list that the OpenAI and Anthropic model endpoints both return.</summary>
internal static class ModelList
{
    private const int MaxBytes = 2 * 1024 * 1024;

    public static async Task<IReadOnlyList<string>> FetchAsync(HttpClient http, string url, IEnumerable<(string Name, string Value)> headers, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        foreach (var (name, value) in headers)
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        // Throws when the body is larger than the limit.
        await response.Content.LoadIntoBufferAsync(MaxBytes, ct);
        await using var limited = await response.Content.ReadAsStreamAsync(ct);
        using var document = await System.Text.Json.JsonDocument.ParseAsync(limited, cancellationToken: ct);
        if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != System.Text.Json.JsonValueKind.Array)
        {
            return [];
        }

        return [.. data.EnumerateArray()
            .Select(item => item.TryGetProperty("id", out var id) ? id.GetString() : null)
            .OfType<string>()
            .Where(id => id.Length > 0)];
    }
}
