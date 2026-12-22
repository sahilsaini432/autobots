using System.Text.Json;
using Autobots.Auth;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Models;

public sealed class SubscriptionCredentials(AutobotsDbContext db, SecretProtector secrets, SubscriptionOAuth oauth)
{
    public Task<ModelEndpoint> ResolveAsync(ModelConnection connection, CancellationToken ct)
    {
        SubscriptionCredential? refreshed = null;
        return db.Database.CreateExecutionStrategy().ExecuteAsync(async token =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(token);
            var locked = await db.ModelConnections.FromSql($"SELECT * FROM model_connections WHERE id = {connection.Id} FOR UPDATE")
                .SingleOrDefaultAsync(token) ?? throw new NotFoundException("This connection does not exist.");
            if (locked.EncryptedApiKey is null)
            {
                throw new InvalidRequestException("Sign in to this provider again.");
            }

            var credential = JsonSerializer.Deserialize<SubscriptionCredential>(secrets.Unprotect(locked.EncryptedApiKey))
                ?? throw new InvalidRequestException("Sign in to this provider again.");
            if (credential.ExpiresAt <= DateTimeOffset.UtcNow.AddMinutes(5))
            {
                refreshed ??= locked.Kind == SubscriptionOAuth.Claude
                    ? await oauth.RefreshClaudeAsync(credential.Refresh, token)
                    : await oauth.RefreshCopilotAsync(credential.Refresh, credential.EnterpriseDomain, token);
                credential = refreshed;
                locked.EncryptedApiKey = secrets.Protect(JsonSerializer.Serialize(credential));
                await db.SaveChangesAsync(token);
            }

            await tx.CommitAsync(token);
            string? baseUrl = null;
            if (locked.Kind == SubscriptionOAuth.Copilot)
            {
                // An enterprise domain has its own API host; without one the token names the host.
                baseUrl = credential.EnterpriseDomain is { } domain
                    ? $"https://copilot-api.{domain}"
                    : CopilotBaseUrl(credential.Access);
            }

            return new ModelEndpoint(baseUrl, credential.Access);
        }, ct);
    }

    private static string CopilotBaseUrl(string token)
    {
        var host = token.Split(';').FirstOrDefault(part => part.StartsWith("proxy-ep=", StringComparison.Ordinal))?["proxy-ep=".Length..];
        return host switch
        {
            "proxy.individual.githubcopilot.com" => "https://api.individual.githubcopilot.com",
            "proxy.business.githubcopilot.com" => "https://api.business.githubcopilot.com",
            "proxy.enterprise.githubcopilot.com" => "https://api.enterprise.githubcopilot.com",
            _ => "https://api.individual.githubcopilot.com",
        };
    }
}
