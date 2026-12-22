using System.Net;
using System.Text;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Autobots.Web.Tests;

internal sealed class FakeModels : IModelApiClient
{
    public IReadOnlyList<ModelConnectionInfo> Connections { get; set; } = [];

    /// <summary>The id that a create gives to the new connection, so a test can follow the redirect.</summary>
    public Guid CreatedConnectionId { get; set; } = Guid.NewGuid();

    public List<string> Calls { get; } = [];

    public Task<IReadOnlyList<ProviderInfo>> ProvidersAsync(CancellationToken c) =>
        Task.FromResult<IReadOnlyList<ProviderInfo>>(
        [
            new("anthropic-subscription", "Claude Pro/Max", false, new("auth-url", "Sign in with Claude", "Claude Pro/Max")),
            new("github-copilot", "GitHub Copilot", false, new("device-code", "Sign in with GitHub Copilot", "Copilot", EnterpriseDomain: true)),
            new("openai-compatible", "OpenAI compatible", true),
        ]);

    public Task<IReadOnlyList<ModelConnectionInfo>> ConnectionsAsync(CancellationToken c) => Task.FromResult(Connections);

    public Task<ModelCreateResult> CreateConnectionAsync(ConnectionInput input, CancellationToken c)
    {
        Calls.Add($"create {input.Kind} {input.BaseUrl}");
        return Task.FromResult(new ModelCreateResult(true, CreatedConnectionId, null));
    }

    public Task<ModelOAuthStartResult> StartOAuthAsync(string provider, string? enterpriseDomain, CancellationToken c)
    {
        Calls.Add($"start {provider} {enterpriseDomain}");
        return Task.FromResult(new ModelOAuthStartResult(false, null, "Not configured."));
    }

    public Task<ModelOAuthStatusResult> OAuthStatusAsync(Guid loginId, CancellationToken c) =>
        Task.FromResult(new ModelOAuthStatusResult(false, null, "Not configured."));

    public Task<ModelOAuthCompleteResult> CompleteOAuthAsync(Guid loginId, string code, CancellationToken c) =>
        Task.FromResult(new ModelOAuthCompleteResult(false, null, "Not configured."));

    public Task<ModelWriteResult> UpdateConnectionAsync(Guid id, ConnectionInput input, CancellationToken c)
    {
        Calls.Add($"update {id} {input.Name} {input.BaseUrl} {input.ApiKey}");
        return Task.FromResult(new ModelWriteResult(true, null));
    }

    public Task<ModelListInfo> ModelsAsync(Guid id, CancellationToken c) => Task.FromResult(new ModelListInfo(["m-one", "m-two"], null));

    public Task<ModelWriteResult> DeleteConnectionAsync(Guid id, CancellationToken c) => Task.FromResult(new ModelWriteResult(true, null));

    public Task<ModelTestResult> TestConnectionAsync(Guid id, CancellationToken c) => Task.FromResult(new ModelTestResult(true, "The connection works."));

    public Task<IReadOnlyList<RoleInfo>> AccountRolesAsync(CancellationToken c) => Task.FromResult<IReadOnlyList<RoleInfo>>([]);

    public Task<SpaceRolesInfo> SpaceRolesAsync(Guid spaceId, CancellationToken c) => Task.FromResult(new SpaceRolesInfo([], []));

    public Task<ModelWriteResult> SetRoleAsync(Guid? spaceId, string role, Guid connectionId, string modelId, CancellationToken c)
    {
        Calls.Add($"set {role} {connectionId} {modelId}");
        return Task.FromResult(new ModelWriteResult(true, null));
    }

    public Task<ModelWriteResult> ClearRoleAsync(Guid? spaceId, string role, CancellationToken c)
    {
        Calls.Add($"clear {role}");
        return Task.FromResult(new ModelWriteResult(true, null));
    }
}
