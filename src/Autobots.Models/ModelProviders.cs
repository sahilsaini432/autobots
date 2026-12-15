using System.ClientModel;
using System.ClientModel.Primitives;
using Anthropic;
using Microsoft.Extensions.AI;
using OpenAI;

namespace Autobots.Models;

/// <summary>A base URL that the UI offers as a starting point for a provider.</summary>
public sealed record ModelPreset(string Label, string BaseUrl, bool ApiKeyRequired);

/// <summary>What the UI needs to show a provider. The server sends the labels and the defaults.</summary>
public sealed record ModelProviderInfo(string Id, string Label, bool BaseUrlRequired, string? DefaultBaseUrl, IReadOnlyList<ModelPreset> Presets);

public sealed record ModelEndpoint(string? BaseUrl, string? ApiKey);

/// <summary>A protocol that can talk to a model. A provider builds an <see cref="IChatClient"/> and nothing else.</summary>
public interface IModelProvider
{
    ModelProviderInfo Info { get; }

    /// <summary>Builds a client that sends all requests through <paramref name="http"/> and does not retry.</summary>
    IChatClient CreateClient(ModelEndpoint endpoint, string modelId, HttpClient http);
}

public sealed class ModelProviders
{
    private readonly Dictionary<string, IModelProvider> _byId;

    public ModelProviders(IEnumerable<IModelProvider> providers) => _byId = providers.ToDictionary(p => p.Info.Id);

    public IReadOnlyList<ModelProviderInfo> List() => _byId.Values.Select(p => p.Info).ToList();

    public IModelProvider? Find(string? kind) => kind is not null && _byId.TryGetValue(kind, out var provider) ? provider : null;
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
}

public sealed class AnthropicProvider : IModelProvider
{
    public const string Kind = "anthropic";

    public ModelProviderInfo Info { get; } = new(Kind, "Anthropic", false, null, []);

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
}
