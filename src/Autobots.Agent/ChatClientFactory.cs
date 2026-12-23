using Autobots.Models;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace Autobots.Agent;

/// <summary>A model that a run pinned in its checkpoint: the connection and the model id.</summary>
public sealed record ModelPin(Guid ConnectionId, string ModelId);

/// <summary>A client with the pin of the model behind it. The caller disposes the client.</summary>
public sealed record ModelClient(IChatClient Client, ModelPin Pin) : IDisposable
{
    public void Dispose() => Client.Dispose();
}

/// <summary>Builds the model client for a run. Tests replace it with a fake client.</summary>
public interface IChatClientFactory
{
    /// <summary>
    /// Returns a client for a role. When <paramref name="pin"/> is set, the client uses the pinned model and ignores the role settings.
    /// For the main role, the model of the bot wins when the bot has one.
    /// Returns null when the role has no model and no pin. The caller disposes the client.
    /// </summary>
    Task<ModelClient?> CreateAsync(Guid spaceId, Guid accountId, Guid botId, string role, ModelPin? pin, CancellationToken cancellationToken);
}

/// <summary>Resolves a role of the space and builds a client with the provider of its connection.</summary>
public sealed class ModelChatClientFactory(IServiceScopeFactory scopes, ModelProviders providers) : IChatClientFactory
{
    // A reply can last for minutes, so the client has no time limit. The run owns the time limit.
    private static readonly HttpClient Http = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    {
        Timeout = System.Threading.Timeout.InfiniteTimeSpan,
    };

    public async Task<ModelClient?> CreateAsync(Guid spaceId, Guid accountId, Guid botId, string role, ModelPin? pin, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<ModelConnectionService>();
        ResolvedModel? resolved;
        if (pin is not null)
        {
            resolved = await service.ResolvePinnedAsync(pin.ConnectionId, pin.ModelId, cancellationToken)
                ?? throw new PermanentRunException("The model connection of this run was deleted.");
        }
        else
        {
            resolved = await service.ResolveAsync(spaceId, accountId, botId, role, cancellationToken);
        }

        if (resolved is null)
        {
            return null;
        }

        var provider = providers.Find(resolved.Kind)
            ?? throw new PermanentRunException("The provider of the model connection is not supported.");
        return new ModelClient(provider.CreateClient(resolved.Endpoint, resolved.ModelId, Http), new ModelPin(resolved.ConnectionId, resolved.ModelId));
    }
}
