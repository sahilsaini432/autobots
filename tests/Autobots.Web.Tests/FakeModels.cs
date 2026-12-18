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

    public List<string> Calls { get; } = [];

    public Task<IReadOnlyList<ProviderInfo>> ProvidersAsync(CancellationToken c) =>
        Task.FromResult<IReadOnlyList<ProviderInfo>>(
        [
            new("anthropic", "Anthropic", false, null, 1, "claude-haiku-5-5"),
            new("openrouter", "OpenRouter", false, "https://openrouter.ai/api/v1", 3, "anthropic/claude-haiku-5.5"),
            new("github-copilot", "GitHub Copilot", false, null, null, null, new("device-code", "Sign in with GitHub Copilot", "Copilot")),
            new("ollama", "Ollama", true, "http://localhost:11434/v1"),
        ]);

    public Task<IReadOnlyList<ModelConnectionInfo>> ConnectionsAsync(CancellationToken c) => Task.FromResult(Connections);

    public Task<ModelWriteResult> CreateConnectionAsync(ConnectionInput input, CancellationToken c) => Task.FromResult(new ModelWriteResult(true, null));

    public Task<ModelOAuthStartResult> StartOAuthAsync(string provider, string name, string? defaultModelId, CancellationToken c) =>
        Task.FromResult(new ModelOAuthStartResult(false, null, "Not configured."));

    public Task<ModelOAuthStatusResult> OAuthStatusAsync(Guid loginId, CancellationToken c) =>
        Task.FromResult(new ModelOAuthStatusResult(false, null, "Not configured."));

    public Task<ModelOAuthCompleteResult> CompleteOAuthAsync(Guid loginId, string code, CancellationToken c) =>
        Task.FromResult(new ModelOAuthCompleteResult(false, null, "Not configured."));

    public Task<ModelWriteResult> UpdateConnectionAsync(Guid id, ConnectionInput input, CancellationToken c)
    {
        Calls.Add($"update {id} {input.Name} {input.BaseUrl}");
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
