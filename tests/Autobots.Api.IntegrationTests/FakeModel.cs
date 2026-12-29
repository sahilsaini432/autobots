using System.Runtime.CompilerServices;
using Autobots.Agent;
using Microsoft.Extensions.AI;

namespace Autobots.Api.IntegrationTests;

/// <param name="Index">The number of the call, from zero.</param>
/// <param name="Messages">What the run sent to the model.</param>
/// <param name="Cancellation">Ends when the run stops the call.</param>
/// <param name="Options">The options of the call. The tools that the model can use are in it.</param>
internal sealed record FakeCall(int Index, IReadOnlyList<ChatMessage> Messages, CancellationToken Cancellation, ChatOptions? Options = null);

/// <summary>A model that streams the tokens of a script. No network is used. It is also the factory that gives itself to a run.</summary>
public sealed class FakeModel : IChatClientFactory, IChatClient
{
    private readonly List<FakeCall> _calls = [];

    internal Func<FakeCall, IAsyncEnumerable<string>> Script { get; set; } = _ => Tokens("Hello", " from", " the", " fake", " model.");

    /// <summary>When set, this script gives whole updates, so a test can add tool calls. It replaces <see cref="Script"/>.</summary>
    internal Func<FakeCall, IAsyncEnumerable<ChatResponseUpdate>>? UpdateScript { get; set; }

    /// <summary>When set, the approval role has a model that always answers with this text. Otherwise the role has no model.</summary>
    internal string? ApprovalAnswer { get; set; }

    /// <summary>The pins that the runs asked for, by role. A test reads them to see which model a run used.</summary>
    internal List<(string Role, ModelPin? Pin)> Requests { get; } = [];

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
        UpdateScript = null;
        ApprovalAnswer = null;
        Requests.Clear();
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

    /// <summary>A tool call as the model sends it.</summary>
    internal static async IAsyncEnumerable<ChatResponseUpdate> ToolCall(string name, Dictionary<string, object?> arguments, string callId = "call-1")
    {
        await Task.Yield();
        yield return new ChatResponseUpdate(ChatRole.Assistant, [new FunctionCallContent(callId, name, arguments)]);
    }

    internal static async IAsyncEnumerable<ChatResponseUpdate> Text(params string[] tokens)
    {
        foreach (var token in tokens)
        {
            await Task.Yield();
            yield return new ChatResponseUpdate(ChatRole.Assistant, token);
        }
    }

    public Task<ModelClient?> CreateAsync(Guid spaceId, Guid accountId, Guid botId, string role, ModelPin? pin, CancellationToken cancellationToken)
    {
        lock (Requests)
        {
            Requests.Add((role, pin));
        }

        ModelClient? client = role switch
        {
            "main" => new ModelClient(this, pin ?? new ModelPin(Guid.Empty, "fake")),
            "approval" when ApprovalAnswer is { } answer => new ModelClient(new AnswerClient(answer), pin ?? new ModelPin(Guid.Empty, "fake-approval")),
            _ => null,
        };
        return Task.FromResult(client);
    }

    /// <summary>A model that always gives the same text.</summary>
    private sealed class AnswerClient(string answer) : IChatClient
    {
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            yield return new ChatResponseUpdate(ChatRole.Assistant, answer);
        }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        // The request for a chat name is not a turn of a run, so a script and the call list do not see it.
        if (messages.First().Text == ChatTitlePrompts.System)
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, "\"A short   chat name.\"\n");
            yield break;
        }

        FakeCall call;
        lock (_calls)
        {
            call = new FakeCall(_calls.Count, [.. messages], cancellationToken, options);
            _calls.Add(call);
        }

        if (UpdateScript is { } updates)
        {
            await foreach (var update in updates(call).WithCancellation(cancellationToken))
            {
                yield return update;
            }

            yield break;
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
