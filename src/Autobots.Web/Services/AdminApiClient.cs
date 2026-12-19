namespace Autobots.Web.Services;

/// <summary>Calls the admin API with the cookie session of the current browser request.</summary>
public sealed class AdminApiClient(HttpClient http, IHttpContextAccessor accessor) : IAdminApiClient
{
    public Task<IReadOnlyList<AdminAccount>> ListAccountsAsync(string? search, CancellationToken cancellationToken) =>
        ListAsync<AdminAccount>($"/api/admin/accounts?q={Uri.EscapeDataString(search ?? "")}", cancellationToken);

    public Task<string?> SetAdminAsync(Guid accountId, bool isAdmin, CancellationToken cancellationToken) =>
        ApiCalls.ChangeAsync(http, accessor, HttpMethod.Put, $"/api/admin/accounts/{accountId}/admin", new { isAdmin }, cancellationToken);

    public Task<IReadOnlyList<AdminSpace>> ListSpacesAsync(string? search, CancellationToken cancellationToken) =>
        ListAsync<AdminSpace>($"/api/admin/spaces?q={Uri.EscapeDataString(search ?? "")}", cancellationToken);

    public Task<IReadOnlyList<AdminRun>> ListRunsAsync(string? status, CancellationToken cancellationToken) =>
        ListAsync<AdminRun>($"/api/admin/runs?status={Uri.EscapeDataString(status ?? "")}", cancellationToken);

    public Task<IReadOnlyList<AdminComputer>> ListComputersAsync(CancellationToken cancellationToken) =>
        ListAsync<AdminComputer>("/api/admin/computers", cancellationToken);

    public Task<IReadOnlyList<AdminExperiment>> ListExperimentsAsync(CancellationToken cancellationToken) =>
        ListAsync<AdminExperiment>("/api/admin/experiments", cancellationToken);

    public Task<string?> SetExperimentAsync(string key, bool enabled, CancellationToken cancellationToken) =>
        ApiCalls.ChangeAsync(http, accessor, HttpMethod.Put, $"/api/admin/experiments/{Uri.EscapeDataString(key)}", new { enabled }, cancellationToken);

    private async Task<IReadOnlyList<T>> ListAsync<T>(string path, CancellationToken cancellationToken) =>
        await ApiCalls.ReadAsync<List<T>>(http, accessor, path, cancellationToken) ?? [];
}
