using System.ClientModel;
using System.ClientModel.Primitives;
using Microsoft.Extensions.AI;
using OpenAI;

namespace Autobots.Models;

/// <summary>How a provider offers a sign-in with a subscription. <paramref name="Mode"/> is <c>auth-url</c> or <c>device-code</c>.</summary>
/// <param name="EnterpriseDomain">True when a company can sign in at its own address.</param>
public sealed record ModelSignInInfo(string Mode, string LoginLabel, string Hint, bool EnterpriseDomain = false);

/// <summary>What the UI needs to show a provider. The server sends the labels, so the UI holds no list of providers.</summary>
/// <param name="BaseUrlRequired">True when the person must give the address.</param>
public sealed record ModelProviderInfo(string Id, string Label, bool BaseUrlRequired, ModelSignInInfo? SignIn = null);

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

/// <summary>The protocols that a person can connect, in registration order.</summary>
public sealed class ModelProviders
{
    private readonly List<IModelProvider> _providers;
    private readonly Dictionary<string, IModelProvider> _byId;

    public ModelProviders(IEnumerable<IModelProvider> providers)
    {
        _providers = [.. providers];
        _byId = _providers.ToDictionary(p => p.Info.Id);
    }

    /// <summary>Returns the provider infos in registration order.</summary>
    public IReadOnlyList<ModelProviderInfo> List() => [.. _providers.Select(p => p.Info)];

    public IModelProvider? Find(string? kind) => kind is null ? null : _byId.GetValueOrDefault(kind);
}

/// <summary>Any server with the OpenAI chat protocol: OpenAI, Ollama, OpenRouter, vLLM.</summary>
public sealed class OpenAiCompatibleProvider : IModelProvider
{
    public const string Kind = "openai-compatible";

    public ModelProviderInfo Info { get; } = new(Kind, "OpenAI compatible", true);

    public IChatClient CreateClient(ModelEndpoint endpoint, string modelId, HttpClient http) =>
        CreateOpenAiClient(endpoint, http).GetChatClient(modelId).AsIChatClient();

    /// <summary>Builds the SDK client for <paramref name="endpoint"/> with the key and no retries.</summary>
    internal static OpenAIClient CreateOpenAiClient(ModelEndpoint endpoint, HttpClient http)
    {
        var options = new OpenAIClientOptions
        {
            Endpoint = new Uri(endpoint.BaseUrl!),
            Transport = new HttpClientPipelineTransport(http),
            RetryPolicy = new ClientRetryPolicy(0),
        };
        // A local server such as Ollama needs no key, but the client needs a value.
        var key = string.IsNullOrEmpty(endpoint.ApiKey) ? "none" : endpoint.ApiKey;
        return new OpenAIClient(new ApiKeyCredential(key), options);
    }

    public Task<IReadOnlyList<string>> ListModelsAsync(ModelEndpoint endpoint, HttpClient http, CancellationToken ct) =>
        ModelList.FetchAsync(http, $"{endpoint.BaseUrl!.TrimEnd('/')}/models", string.IsNullOrEmpty(endpoint.ApiKey) ? [] : [("Authorization", $"Bearer {endpoint.ApiKey}")], ct);
}

/// <summary>Reads the <c>data[].id</c> list that the OpenAI and Anthropic model endpoints both return.</summary>
internal static class ModelList
{
    private const int MaxBytes = 2 * 1024 * 1024;

    public static async Task<IReadOnlyList<string>> FetchAsync(HttpClient http, string url, IEnumerable<(string Name, string Value)> headers, CancellationToken ct)
    {
        var items = await FetchItemsAsync(http, url, headers, ct);
        return [.. items
            .Select(item => item.TryGetProperty("id", out var id) ? id.GetString() : null)
            .OfType<string>()
            .Where(id => id.Length > 0)];
    }

    /// <summary>Returns the cloned <c>data[]</c> items, so a caller can read fields after the response is gone.</summary>
    public static async Task<IReadOnlyList<System.Text.Json.JsonElement>> FetchItemsAsync(HttpClient http, string url, IEnumerable<(string Name, string Value)> headers, CancellationToken ct)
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

        return [.. data.EnumerateArray().Select(item => item.Clone())];
    }
}
