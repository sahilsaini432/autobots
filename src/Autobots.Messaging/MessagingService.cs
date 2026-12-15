using Autobots.Auth;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Autobots.Models;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Messaging;

/// <summary>A connection as a client sees it. The credential is never part of it.</summary>
public sealed record MessagingConnectionDto(string Provider, string Label, string ExternalName, DateTimeOffset CreatedAt);

public sealed record ConnectRequest(string? Credential);

/// <summary>Connects a bot to a messaging app. A change tells the process that holds the connection with a notification.</summary>
public sealed class MessagingService(AutobotsDbContext db, MessagingProviders providers, SecretProtector protector)
{
    public const string Channel = "autobots_messaging";
    public const int MaxCredential = 500;

    public async Task<List<MessagingConnectionDto>> ListAsync(Guid spaceId, Guid botId, CancellationToken ct)
    {
        await EnsureBotAsync(spaceId, botId, ct);
        var rows = await db.MessagingConnections.Where(c => c.BotId == botId).OrderBy(c => c.CreatedAt).ToListAsync(ct);
        return rows.Select(ToDto).ToList();
    }

    /// <summary>Checks the credential with the app, then stores it encrypted. A second call for the same app replaces the credential.</summary>
    public async Task<MessagingConnectionDto> ConnectAsync(Guid spaceId, Guid accountId, Guid botId, string provider, ConnectRequest request, CancellationToken ct)
    {
        var app = MessagingCatalog.Find(provider);
        await EnsureBotAsync(spaceId, botId, ct);
        var credential = request.Credential?.Trim() ?? "";
        if (credential.Length == 0)
        {
            throw new InvalidRequestException($"Enter the {app.CredentialLabel.ToLowerInvariant()}.");
        }

        if (credential.Length > MaxCredential)
        {
            throw new InvalidRequestException($"The {app.CredentialLabel.ToLowerInvariant()} is too long.");
        }

        var name = await providers.Get(app.Id).VerifyAsync(credential, ct);
        var connection = await db.MessagingConnections.FirstOrDefaultAsync(c => c.BotId == botId && c.Provider == app.Id, ct);
        if (connection is null)
        {
            connection = new MessagingConnection
            {
                SpaceId = spaceId,
                BotId = botId,
                AccountId = accountId,
                Provider = app.Id,
                EncryptedCredential = protector.Protect(credential),
                ExternalName = name,
            };
            db.MessagingConnections.Add(connection);
        }
        else
        {
            connection.EncryptedCredential = protector.Protect(credential);
            connection.ExternalName = name;
        }

        await db.SaveChangesAsync(ct);
        await NotifyAsync(connection.Id, ct);
        return ToDto(connection);
    }

    public async Task DisconnectAsync(Guid spaceId, Guid botId, string provider, CancellationToken ct)
    {
        var app = MessagingCatalog.Find(provider);
        await EnsureBotAsync(spaceId, botId, ct);
        var connection = await db.MessagingConnections.FirstOrDefaultAsync(c => c.BotId == botId && c.Provider == app.Id, ct)
            ?? throw new NotFoundException("This bot is not connected to this app.");
        db.MessagingConnections.Remove(connection);
        await db.SaveChangesAsync(ct);
        await NotifyAsync(connection.Id, ct);
    }

    private async Task EnsureBotAsync(Guid spaceId, Guid botId, CancellationToken ct)
    {
        if (!await db.Bots.AnyAsync(b => b.Id == botId && b.SpaceId == spaceId && b.ArchivedAt == null, ct))
        {
            throw new NotFoundException("This bot does not exist.");
        }
    }

    private async Task NotifyAsync(Guid connectionId, CancellationToken ct) =>
        await db.Database.ExecuteSqlAsync($"SELECT pg_notify({Channel}, {connectionId.ToString("D")})", ct);

    private static MessagingConnectionDto ToDto(MessagingConnection c) =>
        new(c.Provider, MessagingCatalog.Find(c.Provider).Label, c.ExternalName, c.CreatedAt);
}
