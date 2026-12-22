using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace Autobots.Models;

/// <summary>Chooses the protocol on the first call, because the model list can arrive later than the client.</summary>
internal sealed class CopilotChatClient(Func<CancellationToken, Task<bool>> usesResponses, ModelEndpoint endpoint, string modelId, HttpClient http) : IChatClient
{
    private IChatClient? _inner;

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> chatMessages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        await (await InnerAsync(cancellationToken)).GetResponseAsync(chatMessages, options, cancellationToken);

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> chatMessages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var inner = await InnerAsync(cancellationToken);
        await foreach (var update in inner.GetStreamingResponseAsync(chatMessages, options, cancellationToken))
        {
            yield return update;
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        _inner?.GetService(serviceType, serviceKey);

    public void Dispose() => _inner?.Dispose();

    private async Task<IChatClient> InnerAsync(CancellationToken ct)
    {
        if (_inner is not null)
        {
            return _inner;
        }

        var client = OpenAiCompatibleProvider.CreateOpenAiClient(endpoint, http);
        // Copilot serves some models only on the Responses API, which the SDK marks experimental.
#pragma warning disable OPENAI001
        var inner = await usesResponses(ct)
            ? client.GetResponsesClient().AsIChatClient(modelId)
            : client.GetChatClient(modelId).AsIChatClient();
#pragma warning restore OPENAI001
        return _inner = inner;
    }
}
