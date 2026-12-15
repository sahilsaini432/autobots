using Autobots.Models;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace Autobots.Agent;

/// <summary>Builds the model client for a run. Tests replace it with a fake client.</summary>
public interface IChatClientFactory
{
    /// <summary>Returns a client for the <c>main</c> role. The caller disposes it. Throws <see cref="PermanentRunException"/> when no model is set.</summary>
    Task<IChatClient> CreateAsync(Guid spaceId, Guid accountId, CancellationToken cancellationToken);
}

/// <summary>Resolves the <c>main</c> role of the space and builds a client with the provider of its connection.</summary>
public sealed class ModelChatClientFactory(IServiceScopeFactory scopes, ModelProviders providers) : IChatClientFactory
{
    // A reply can last for minutes, so the client has no time limit. The run owns the time limit.
    private static readonly HttpClient Http = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    {
        Timeout = System.Threading.Timeout.InfiniteTimeSpan,
    };

    public async Task<IChatClient> CreateAsync(Guid spaceId, Guid accountId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var resolved = await scope.ServiceProvider.GetRequiredService<ModelConnectionService>()
            .ResolveAsync(spaceId, accountId, ModelRoles.Main, cancellationToken);
        if (resolved is null)
        {
            throw new PermanentRunException("No model is set for the main role. Choose one in the model settings.");
        }

        var provider = providers.Find(resolved.Kind)
            ?? throw new PermanentRunException("The provider of the model connection is not supported.");
        return provider.CreateClient(resolved.Endpoint, resolved.ModelId, Http);
    }
}
