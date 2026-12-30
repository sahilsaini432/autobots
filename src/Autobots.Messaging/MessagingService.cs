using Autobots.Auth;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Autobots.Models;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json.Linq;

namespace Autobots.Messaging;

/// <summary>A connection as a client sees it. The credential is never part of it.</summary>
public sealed record MessagingConnectionDto(string Provider, string Label, string ExternalName, DateTimeOffset CreatedAt);

public sealed record MessagingDestinationDto(Guid ThreadId, string Name);

public sealed record NotificationDestinationRequest(Guid? ThreadId);

/// <summary>The values of the fields of one app, by field name. The keys arrive exactly as sent.</summary>
public sealed record ConnectRequest(Dictionary<string, string?>? Fields);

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
        var credential = BuildCredential(app, request);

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

    public async Task<List<MessagingDestinationDto>> DestinationsAsync(Guid spaceId, Guid accountId, Guid botId, string provider, CancellationToken ct)
    {
        await EnsureBotAsync(spaceId, botId, ct);
        return await (from c in db.MessagingConversations
                      join connection in db.MessagingConnections on c.ConnectionId equals connection.Id
                      where connection.BotId == botId && connection.AccountId == accountId && connection.Provider == provider && c.IsDirect
                      orderby c.CreatedAt descending, c.Id
                      select new MessagingDestinationDto(c.ThreadId, c.DirectName ?? "Direct chat")).ToListAsync(ct);
    }

    public async Task<Guid?> NotificationDestinationAsync(Guid spaceId, Guid accountId, Guid botId, string provider, CancellationToken ct)
    {
        await EnsureBotAsync(spaceId, botId, ct);
        return await (from c in db.MessagingConversations
                      join connection in db.MessagingConnections on c.ConnectionId equals connection.Id
                      where connection.BotId == botId && connection.AccountId == accountId && connection.Provider == provider && c.NotificationsEnabled
                      select (Guid?)c.ThreadId).FirstOrDefaultAsync(ct);
    }

    public async Task SetNotificationDestinationAsync(Guid spaceId, Guid accountId, Guid botId, string provider, NotificationDestinationRequest request, CancellationToken ct)
    {
        await EnsureBotAsync(spaceId, botId, ct);
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var connections = await db.MessagingConnections
                .FromSql($"SELECT * FROM messaging_connections WHERE bot_id = {botId} AND account_id = {accountId} ORDER BY id FOR UPDATE")
                .ToListAsync(ct);
            var connection = connections.SingleOrDefault(c => c.Provider == provider)
                ?? throw new ForbiddenException("Only the person who connected this app can choose its notification chat.");
            var destinations = await db.MessagingConversations.Where(c => c.ConnectionId == connection.Id).ToListAsync(ct);
            if (request.ThreadId is { } threadId && !destinations.Any(c => c.ThreadId == threadId && c.IsDirect))
            {
                throw new InvalidRequestException("Choose a direct chat from this messaging connection.");
            }

            var connectionIds = request.ThreadId is null ? [connection.Id] : connections.Select(c => c.Id).ToList();
            await db.MessagingConversations.Where(c => connectionIds.Contains(c.ConnectionId))
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.NotificationsEnabled, false), ct);
            if (request.ThreadId is { } selected)
            {
                await db.MessagingConversations.Where(c => c.ConnectionId == connection.Id && c.ThreadId == selected && c.IsDirect)
                    .ExecuteUpdateAsync(s => s.SetProperty(c => c.NotificationsEnabled, true), ct);
            }

            await transaction.CommitAsync(ct);
        });
    }

    /// <summary>
    /// Checks each field of the app and makes the one credential string for the provider. Names that the app does not have are ignored.
    /// An app with one field gets the plain value. An app with more fields gets a JSON object with the field names and values, in catalog order.
    /// </summary>
    private static string BuildCredential(MessagingApp app, ConnectRequest request)
    {
        var values = new List<KeyValuePair<string, string>>(app.Fields.Count);
        foreach (var field in app.Fields)
        {
            var value = request.Fields is not null && request.Fields.TryGetValue(field.Name, out var sent) ? sent?.Trim() ?? "" : "";
            var label = LowerFirst(field.Label);
            if (value.Length == 0)
            {
                if (field.Optional)
                {
                    continue;
                }

                throw new InvalidRequestException($"Enter the {label}.");
            }

            if (value.Length > MaxCredential)
            {
                throw new InvalidRequestException($"The {label} is too long.");
            }

            values.Add(new(field.Name, value));
        }

        if (app.Fields.Count == 1)
        {
            return values[0].Value;
        }

        var json = new JObject();
        foreach (var (name, value) in values)
        {
            json[name] = value;
        }

        return json.ToString(Newtonsoft.Json.Formatting.None);
    }

    private static string LowerFirst(string text) =>
        text.Length == 0 ? text : char.ToLowerInvariant(text[0]) + text[1..];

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
