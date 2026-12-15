using System.Security.Cryptography;
using System.Text;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Auth.ApiKeys;

public sealed record ApiKeyInfo(Guid Id, string Name, string Prefix, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt, DateTimeOffset? RevokedAt);

/// <summary>The only response that holds the secret. The API never returns it again.</summary>
public sealed record CreatedApiKey(Guid Id, string Name, string Prefix, DateTimeOffset CreatedAt, string Secret);

public sealed class ApiKeyService(AutobotsDbContext db)
{
    /// <summary>Every secret starts with this text, so the API can tell a key from a bearer token.</summary>
    public const string SecretPrefix = "ab_";

    private const int MaxNameLength = 100;
    private const int ShownPrefixLength = 8;

    public async Task<CreatedApiKey> CreateAsync(Guid accountId, string? name, CancellationToken cancellationToken)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > MaxNameLength)
        {
            throw new InvalidRequestException($"A key name of 1 to {MaxNameLength} characters is required.");
        }

        var secret = SecretPrefix + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        var key = new ApiKey
        {
            AccountId = accountId,
            Name = trimmed,
            Prefix = secret[..ShownPrefixLength],
            SecretHash = Hash(secret),
        };
        db.ApiKeys.Add(key);
        await db.SaveChangesAsync(cancellationToken);
        return new CreatedApiKey(key.Id, key.Name, key.Prefix, key.CreatedAt, secret);
    }

    public async Task<IReadOnlyList<ApiKeyInfo>> ListAsync(Guid accountId, CancellationToken cancellationToken) =>
        await db.ApiKeys.AsNoTracking()
            .Where(k => k.AccountId == accountId)
            .OrderByDescending(k => k.CreatedAt)
            .Select(k => new ApiKeyInfo(k.Id, k.Name, k.Prefix, k.CreatedAt, k.LastUsedAt, k.RevokedAt))
            .ToListAsync(cancellationToken);

    /// <summary>Revokes a key. Revoking a revoked key keeps the first time.</summary>
    public async Task RevokeAsync(Guid accountId, Guid keyId, CancellationToken cancellationToken)
    {
        var key = await db.ApiKeys.FirstOrDefaultAsync(k => k.Id == keyId && k.AccountId == accountId, cancellationToken)
            ?? throw new NotFoundException("The key does not exist.");
        if (key.RevokedAt is null)
        {
            key.RevokedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>Returns the account id of an active key, or null for an unknown or revoked key.</summary>
    public async Task<Guid?> AuthenticateAsync(string secret, CancellationToken cancellationToken)
    {
        var hash = Hash(secret);
        var key = await db.ApiKeys.AsNoTracking()
            .Where(k => k.SecretHash == hash && k.RevokedAt == null)
            .Select(k => new { k.Id, k.AccountId, k.LastUsedAt })
            .FirstOrDefaultAsync(cancellationToken);
        if (key is null)
        {
            return null;
        }

        // Write the last-used time at most once a minute, so a busy script does not write on every request.
        var now = DateTimeOffset.UtcNow;
        if (key.LastUsedAt is null || now - key.LastUsedAt > TimeSpan.FromMinutes(1))
        {
            await db.ApiKeys.Where(k => k.Id == key.Id).ExecuteUpdateAsync(s => s.SetProperty(k => k.LastUsedAt, now), cancellationToken);
        }

        return key.AccountId;
    }

    private static string Hash(string secret) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
}
