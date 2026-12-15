using System.Runtime.CompilerServices;
using Autobots.Agent;
using Microsoft.Extensions.AI;

namespace Autobots.Api.IntegrationTests;

/// <param name="Index">The number of the call, from zero.</param>
/// <param name="Messages">What the run sent to the model.</param>
/// <param name="Cancellation">Ends when the run stops the call.</param>
internal sealed record FakeCall(int Index, IReadOnlyList<ChatMessage> Messages, CancellationToken Cancellation);

/// <summary>A model that streams the tokens of a script. No network is used. It is also the factory that gives itself to a run.</summary>
public sealed class FakeModel : IChatClientFactory, IChatClient
{
    private readonly List<FakeCall> _calls = [];

    internal Func<FakeCall, IAsyncEnumerable<string>> Script { get; set; } = _ => Tokens("Hello", " from", " the", " fake", " model.");

    internal IReadOnlyList<FakeCall> Calls
    {
        get
        {
            lock (_calls)
            {
                return [.. _calls];
            }
        }
    }

    /// <summary>Clears the calls and sets the script. Each test starts with this.</summary>
    internal FakeModel Use(Func<FakeCall, IAsyncEnumerable<string>> script)
    {
        lock (_calls)
        {
            _calls.Clear();
        }

        Script = script;
        return this;
    }

    internal static async IAsyncEnumerable<string> Tokens(params string[] tokens)
    {
        foreach (var token in tokens)
        {
            await Task.Yield();
            yield return token;
        }
    }

    public Task<IChatClient> CreateAsync(Guid spaceId, Guid accountId, CancellationToken cancellationToken) => Task.FromResult<IChatClient>(this);

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        FakeCall call;
        lock (_calls)
        {
            call = new FakeCall(_calls.Count, [.. messages], cancellationToken);
            _calls.Add(call);
        }

        await foreach (var token in Script(call).WithCancellation(cancellationToken))
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, token);
        }
    }

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}
