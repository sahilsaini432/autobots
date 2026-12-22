using Autobots.Auth;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Autobots.Models;

/// <summary>A connection as the API shows it. The key is never part of it.</summary>
public sealed record ConnectionDto(string Id, string Name, string Kind, string? BaseUrl, string? DefaultModelId, bool HasApiKey);

public sealed record ConnectionRequest(string? Name, string? Kind, string? BaseUrl, string? ApiKey, string? DefaultModelId);

/// <summary><paramref name="Source"/> is <c>space</c> or <c>account</c>: where the choice comes from.</summary>
public sealed record RoleDto(string Role, string ConnectionId, string ConnectionName, string ModelId, string Source);

public sealed record ModelListDto(IReadOnlyList<string> Models, string? Error);

public sealed record RoleRequest(Guid? ConnectionId, string? ModelId);

public sealed record SpaceRoles(IReadOnlyList<RoleDto> Overrides, IReadOnlyList<RoleDto> Effective);

/// <summary>A resolved role with the plain key. Only server code that calls a model may hold it.</summary>
public sealed record ResolvedModel(string Kind, ModelEndpoint Endpoint, string ModelId, Guid ConnectionId = default);

public sealed class ModelConnectionService(AutobotsDbContext db, SecretProtector secrets, ModelProviders providers, ConnectionTester tester, SubscriptionCredentials subscriptions, IMemoryCache cache, IHttpClientFactory httpFactory)
{
    public const int MaxName = 80;

    public async Task<List<ConnectionDto>> ListAsync(Guid accountId, CancellationToken ct)
    {
        var rows = await db.ModelConnections.Where(c => c.AccountId == accountId)
            .OrderBy(c => c.Name).ThenBy(c => c.CreatedAt).ToListAsync(ct);
        return rows.Select(ToDto).ToList();
    }

    public async Task<ConnectionDto> CreateAsync(Guid accountId, ConnectionRequest request, CancellationToken ct)
    {
        var connection = new ModelConnection { AccountId = accountId, Name = "", Kind = "" };
        Apply(connection, request, isNew: true);
        db.ModelConnections.Add(connection);
        await db.SaveChangesAsync(ct);
        return ToDto(connection);
    }

    /// <summary>An empty <c>ApiKey</c> keeps the stored key, so the UI never has to hold it.</summary>
    public async Task<ConnectionDto> UpdateAsync(Guid accountId, Guid id, ConnectionRequest request, CancellationToken ct)
    {
        var connection = await FindAsync(accountId, id, ct);
        Apply(connection, request, isNew: false);
        await db.SaveChangesAsync(ct);
        return ToDto(connection);
    }

    public async Task DeleteAsync(Guid accountId, Guid id, CancellationToken ct)
    {
        var connection = await FindAsync(accountId, id, ct);
        db.ModelConnections.Remove(connection);
        await db.SaveChangesAsync(ct);
    }

    public async Task<ConnectionTestResult> TestAsync(Guid accountId, Guid id, string? modelId, CancellationToken ct)
    {
        var connection = await FindAsync(accountId, id, ct);
        var resolved = await ToResolvedAsync(connection, modelId ?? connection.DefaultModelId, ct);
        return await tester.TestAsync(connection.Kind, resolved.Endpoint, resolved.ModelId, ct);
    }

    /// <summary>Lists the models that the provider offers. The answer is kept for a short time. A failure gives an empty list and a reason, so the UI can offer a free text field.</summary>
    public async Task<ModelListDto> ListModelsAsync(Guid accountId, Guid id, CancellationToken ct)
    {
        var connection = await FindAsync(accountId, id, ct);
        // A stored row can name a provider that the server no longer offers.
        var provider = providers.Find(connection.Kind);
        if (provider is null)
        {
            return new([], "This provider is not supported.");
        }

        var resolved = await ToResolvedAsync(connection, null, ct);
        var key = $"models:{id}:{resolved.Endpoint.BaseUrl}:{connection.EncryptedApiKey?.GetHashCode(StringComparison.Ordinal)}";
        if (cache.TryGetValue(key, out IReadOnlyList<string>? cached) && cached is not null)
        {
            return new(cached, null);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            var models = await provider.ListModelsAsync(resolved.Endpoint, httpFactory.CreateClient(ConnectionTester.HttpClientName), timeout.Token);
            cache.Set(key, models, TimeSpan.FromMinutes(5));
            return new(models, null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new([], "The server did not answer in time.");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new([], ConnectionTester.Describe(e, resolved.Endpoint));
        }
    }

    public async Task<List<RoleDto>> AccountRolesAsync(Guid accountId, CancellationToken ct)
    {
        var rows = await db.ModelRoleAssignments.Where(a => a.AccountId == accountId && a.SpaceId == null).ToListAsync(ct);
        return await ToRolesAsync(rows, "account", ct);
    }

    public Task SetAccountRoleAsync(Guid accountId, string role, RoleRequest request, CancellationToken ct) =>
        SetRoleAsync(accountId, null, accountId, role, request, ct);

    public Task ClearAccountRoleAsync(Guid accountId, string role, CancellationToken ct) =>
        ClearRoleAsync(a => a.AccountId == accountId && a.SpaceId == null && a.Role == ValidRole(role), ct);

    public async Task<SpaceRoles> SpaceRolesAsync(Guid spaceId, Guid accountId, CancellationToken ct)
    {
        var overrides = await ToRolesAsync(await db.ModelRoleAssignments.Where(a => a.SpaceId == spaceId).ToListAsync(ct), "space", ct);
        var defaults = await AccountRolesAsync(accountId, ct);
        var effective = ModelRoles.All
            .Select(role => overrides.FirstOrDefault(o => o.Role == role) ?? defaults.FirstOrDefault(d => d.Role == role))
            .OfType<RoleDto>().ToList();
        return new SpaceRoles(overrides, effective);
    }

    public Task SetSpaceRoleAsync(Guid spaceId, Guid accountId, string role, RoleRequest request, CancellationToken ct) =>
        SetRoleAsync(null, spaceId, accountId, role, request, ct);

    public Task ClearSpaceRoleAsync(Guid spaceId, string role, CancellationToken ct) =>
        ClearRoleAsync(a => a.SpaceId == spaceId && a.Role == ValidRole(role), ct);

    /// <summary>
    /// Finds the model for a role. For the main role the model of the bot wins when it is set and its connection is still usable
    /// in the space. Otherwise a space override beats the account default of <paramref name="accountId"/>.
    /// Returns null when no source has a model.
    /// </summary>
    public async Task<ResolvedModel?> ResolveAsync(Guid spaceId, Guid accountId, Guid? botId, string role, CancellationToken ct)
    {
        if (role == ModelRoles.Main && botId is { } id)
        {
            var resolved = await BotModelAsync(spaceId, id, ct);
            if (resolved is not null)
            {
                return resolved;
            }
        }

        var assignment = await db.ModelRoleAssignments.FirstOrDefaultAsync(a => a.SpaceId == spaceId && a.Role == role, ct)
            ?? await db.ModelRoleAssignments.FirstOrDefaultAsync(a => a.AccountId == accountId && a.SpaceId == null && a.Role == role, ct);
        if (assignment is null)
        {
            return null;
        }

        var connection = await db.ModelConnections.FirstAsync(c => c.Id == assignment.ModelConnectionId, ct);
        return await ToResolvedAsync(connection, assignment.ModelId, ct);
    }

    /// <summary>
    /// The model of a bot for the main role. Returns null when the bot has no model or the connection of the bot is gone
    /// or the owner of the connection is no longer a member of the space.
    /// </summary>
    private async Task<ResolvedModel?> BotModelAsync(Guid spaceId, Guid botId, CancellationToken ct)
    {
        var bot = await db.Bots.FirstOrDefaultAsync(b => b.Id == botId && b.SpaceId == spaceId, ct);
        if (bot is not { ModelConnectionId: { } connectionId, ModelId: { } modelId })
        {
            return null;
        }

        var connection = await db.ModelConnections.FirstOrDefaultAsync(c => c.Id == connectionId, ct);
        if (connection is null)
        {
            return null;
        }

        // A connection of the space is always usable. An account connection is usable while its owner stays a member.
        if (connection.SpaceId == spaceId
            || connection.AccountId is { } owner && await db.SpaceMembers.AnyAsync(m => m.SpaceId == spaceId && m.AccountId == owner, ct))
        {
            return await ToResolvedAsync(connection, modelId, ct);
        }

        return null;
    }

    /// <summary>Finds a model that a run pinned in its checkpoint. Returns null when the connection is gone.</summary>
    public async Task<ResolvedModel?> ResolvePinnedAsync(Guid connectionId, string modelId, CancellationToken ct)
    {
        var connection = await db.ModelConnections.FirstOrDefaultAsync(c => c.Id == connectionId, ct);
        return connection is null ? null : await ToResolvedAsync(connection, modelId, ct);
    }

    private async Task SetRoleAsync(Guid? ownerAccountId, Guid? ownerSpaceId, Guid accountId, string role, RoleRequest request, CancellationToken ct)
    {
        role = ValidRole(role);
        var modelId = request.ModelId?.Trim();
        if (request.ConnectionId is not { } connectionId || string.IsNullOrEmpty(modelId))
        {
            throw new InvalidRequestException("Choose a connection and a model.");
        }

        // The caller can only point a role at a connection that the caller owns.
        await FindAsync(accountId, connectionId, ct);
        var existing = await db.ModelRoleAssignments.FirstOrDefaultAsync(
            a => a.Role == role && a.AccountId == ownerAccountId && a.SpaceId == ownerSpaceId, ct);
        if (existing is null)
        {
            db.ModelRoleAssignments.Add(new ModelRoleAssignment
            {
                AccountId = ownerAccountId,
                SpaceId = ownerSpaceId,
                Role = role,
                ModelConnectionId = connectionId,
                ModelId = modelId,
            });
        }
        else
        {
            existing.ModelConnectionId = connectionId;
            existing.ModelId = modelId;
        }

        await db.SaveChangesAsync(ct);
    }

    private async Task ClearRoleAsync(System.Linq.Expressions.Expression<Func<ModelRoleAssignment, bool>> match, CancellationToken ct) =>
        await db.ModelRoleAssignments.Where(match).ExecuteDeleteAsync(ct);

    private async Task<List<RoleDto>> ToRolesAsync(List<ModelRoleAssignment> rows, string source, CancellationToken ct)
    {
        var ids = rows.Select(r => r.ModelConnectionId).ToList();
        var names = await db.ModelConnections.Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        return rows.OrderBy(r => ModelRoles.All.ToList().IndexOf(r.Role))
            .Select(r => new RoleDto(r.Role, r.ModelConnectionId.ToString(), names.GetValueOrDefault(r.ModelConnectionId, ""), r.ModelId, source))
            .ToList();
    }

    private async Task<ModelConnection> FindAsync(Guid accountId, Guid id, CancellationToken ct) =>
        await db.ModelConnections.FirstOrDefaultAsync(c => c.Id == id && c.AccountId == accountId, ct)
        ?? throw new NotFoundException("This connection does not exist.");

    private void Apply(ModelConnection connection, ConnectionRequest request, bool isNew)
    {
        var kind = isNew ? request.Kind?.Trim() : connection.Kind;
        if (providers.Find(kind) is not { } provider)
        {
            throw new InvalidRequestException("Choose a supported provider.");
        }

        if (kind is SubscriptionOAuth.Claude or SubscriptionOAuth.Copilot
            && (isNew || !string.IsNullOrEmpty(request.ApiKey) || !string.IsNullOrWhiteSpace(request.BaseUrl)))
        {
            throw new InvalidRequestException("Sign in to connect this provider.");
        }

        var baseUrl = request.BaseUrl?.Trim();
        if (string.IsNullOrEmpty(baseUrl))
        {
            baseUrl = null;
        }

        if (baseUrl is null ? provider.Info.BaseUrlRequired : !IsHttpUrl(baseUrl))
        {
            throw new InvalidRequestException("Enter a web address that starts with http:// or https://.");
        }

        var name = request.Name?.Trim();
        if (name is { Length: > MaxName })
        {
            throw new InvalidRequestException($"A connection needs a name of up to {MaxName} characters.");
        }

        if (string.IsNullOrEmpty(name))
        {
            if (!provider.Info.BaseUrlRequired)
            {
                // A subscription connection has no address, so no host can be the name.
                throw new InvalidRequestException($"A connection needs a name of up to {MaxName} characters.");
            }

            // An empty name takes the host of the address, for example openrouter.ai.
            name = new Uri(baseUrl!).Host;
            if (name.Length > MaxName)
            {
                name = name[..MaxName];
            }
        }

        connection.Name = name;
        connection.Kind = kind!;
        connection.BaseUrl = baseUrl;
        connection.DefaultModelId = string.IsNullOrWhiteSpace(request.DefaultModelId) ? null : request.DefaultModelId.Trim();
        if (!string.IsNullOrEmpty(request.ApiKey))
        {
            connection.EncryptedApiKey = secrets.Protect(request.ApiKey.Trim());
        }
    }

    private static bool IsHttpUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    private async Task<ResolvedModel> ToResolvedAsync(ModelConnection c, string? modelId, CancellationToken ct)
    {
        var endpoint = c.Kind is SubscriptionOAuth.Claude or SubscriptionOAuth.Copilot
            ? await subscriptions.ResolveAsync(c, ct)
            : new ModelEndpoint(c.BaseUrl, c.EncryptedApiKey is null ? null : secrets.Unprotect(c.EncryptedApiKey));
        return new(c.Kind, endpoint, modelId ?? "", c.Id);
    }

    private static string ValidRole(string role) =>
        ModelRoles.All.Contains(role) ? role : throw new InvalidRequestException("The role must be main, approval or computer-use.");

    internal static ConnectionDto ToDto(ModelConnection c) =>
        new(c.Id.ToString(), c.Name, c.Kind, c.BaseUrl, c.DefaultModelId, c.EncryptedApiKey is not null);
}
