using System.Security.Cryptography;
using System.Text;
using Autobots.Agent.Integrations;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Autobots.Models;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Authentication;
using Newtonsoft.Json.Linq;

namespace Autobots.Agent.Computers;

/// <summary>
/// A server for the computer of a bot. <see cref="Type"/> is <c>http</c> or <c>stdio</c>, as the setup script reads it.
/// <see cref="Variables"/> maps each header or environment name to the variable name that holds its value.
/// </summary>
public sealed record ComputerServer(
    Guid IntegrationId,
    string Slug,
    string Stamp,
    string Type,
    string? Url,
    string? Command,
    IReadOnlyList<string> Args,
    IReadOnlyDictionary<string, string> Variables);

/// <summary>Reads the MCP servers that the computer of a bot and the shell command of a bot get.</summary>
public sealed class ComputerServers(AutobotsDbContext db, SecretProtector protector, McpConnections connections)
{
    /// <summary>
    /// Returns each different <c>http</c> or <c>computer</c> integration attached to a bot of the computer.
    /// <paramref name="taken"/> holds the names on the computer that belong to a person, as stored on the computer.
    /// </summary>
    public async Task<IReadOnlyList<ComputerServer>> ForComputerAsync(Guid computerId, IReadOnlyCollection<string> taken, CancellationToken cancellationToken)
    {
        var rows = await db.Bots.AsNoTracking()
            .Where(b => b.ComputerId == computerId && b.ArchivedAt == null && b.UsesComputer)
            .Join(db.BotIntegrations, b => b.Id, bi => bi.BotId, (_, bi) => bi)
            .Join(db.Integrations, bi => bi.IntegrationId, i => i.Id,
                (_, i) => new { i.Id, i.Name, i.Transport, i.CreatedAt })
            .Where(r => r.Transport == IntegrationCatalog.Http || r.Transport == IntegrationCatalog.Computer)
            .ToListAsync(cancellationToken);
        var distinct = rows.DistinctBy(r => r.Id).ToList();

        foreach (var row in distinct.Where(r => r.Transport == IntegrationCatalog.Http))
        {
            await connections.RefreshTokenAsync(row.Id, cancellationToken);
        }

        var integrations = await db.Integrations.AsNoTracking()
            .Where(i => distinct.Select(r => r.Id).Contains(i.Id))
            .ToListAsync(cancellationToken);
        var byId = integrations.ToDictionary(i => i.Id);
        var slugs = ComputerSetup.Slugs(
            distinct.Select(r => (r.Id, r.Name, r.CreatedAt)),
            TakenSlugs(taken, "server:"));
        var servers = new List<ComputerServer>();
        foreach (var row in distinct)
        {
            if (!byId.TryGetValue(row.Id, out var integration))
            {
                continue;
            }

            var server = Build(integration, slugs[row.Id]);
            if (server is not null)
            {
                servers.Add(server);
            }
        }

        return [.. servers.OrderBy(s => s.Slug, StringComparer.Ordinal)];
    }

    /// <summary>
    /// Returns the variable name and secret value for each server attached to this bot.
    /// A bot without a computer gets nothing.
    /// </summary>
    public async Task<Dictionary<string, string>> EnvironmentAsync(Guid botId, CancellationToken cancellationToken)
    {
        var bot = await db.Bots.AsNoTracking()
            .Where(b => b.Id == botId)
            .Select(b => new { b.ComputerId, b.UsesComputer })
            .FirstOrDefaultAsync(cancellationToken);
        if (bot is not { UsesComputer: true, ComputerId: { } computerId })
        {
            return [];
        }

        var taken = await db.Computers.AsNoTracking()
            .Where(c => c.Id == computerId)
            .Select(c => c.TakenNames)
            .FirstOrDefaultAsync(cancellationToken);
        var servers = await ForComputerAsync(computerId, taken ?? [], cancellationToken);
        var attached = await db.BotIntegrations.AsNoTracking()
            .Where(bi => bi.BotId == botId)
            .Select(bi => bi.IntegrationId)
            .ToListAsync(cancellationToken);
        var attachedIds = new HashSet<Guid>(attached);

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var server in servers)
        {
            if (!attachedIds.Contains(server.IntegrationId))
            {
                continue;
            }

            var integration = await db.Integrations.AsNoTracking()
                .FirstOrDefaultAsync(i => i.Id == server.IntegrationId, cancellationToken);
            if (integration is null)
            {
                continue;
            }

            var config = McpServerConfig.Read(integration, protector);
            if (server.Type == "http")
            {
                var values = HeaderValues(config);
                if (values is null)
                {
                    continue;
                }

                foreach (var (name, variable) in server.Variables)
                {
                    if (values.TryGetValue(name, out var value))
                    {
                        result[variable] = value;
                    }
                }
            }
            else
            {
                foreach (var (name, variable) in server.Variables)
                {
                    if (config.Env.TryGetValue(name, out var value))
                    {
                        result[variable] = value;
                    }
                }
            }
        }

        return result;
    }

    private ComputerServer? Build(Integration integration, string slug)
    {
        var config = McpServerConfig.Read(integration, protector);
        if (integration.Transport == IntegrationCatalog.Http)
        {
            var values = HeaderValues(config);
            if (config.OAuth is not null && values is null)
            {
                return null;
            }

            return new ComputerServer(
                integration.Id,
                slug,
                StampOf(integration),
                "http",
                integration.Url,
                null,
                [],
                VariableNames(slug, values!.Keys));
        }

        if (integration.Transport == IntegrationCatalog.Computer)
        {
            return new ComputerServer(
                integration.Id,
                slug,
                StampOf(integration),
                "stdio",
                null,
                config.Command,
                [.. config.Args],
                VariableNames(slug, config.Env.Keys));
        }

        return null;
    }

    /// <summary>
    /// The header values of an <c>http</c> config. With an OAuth token, <c>Authorization</c> holds
    /// <c>Bearer</c> and the access token. Returns null when the config has an OAuth state but no token.
    /// </summary>
    private static Dictionary<string, string>? HeaderValues(McpServerConfig config)
    {
        var values = new Dictionary<string, string>(config.Headers, StringComparer.Ordinal);
        if (config.OAuth is null)
        {
            return values;
        }

        var token = config.OAuth.Token?.ToObject<TokenContainer>();
        if (token is null || string.IsNullOrEmpty(token.AccessToken))
        {
            return null;
        }

        foreach (var name in values.Keys.Where(k => string.Equals(k, "Authorization", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            values.Remove(name);
        }

        values["Authorization"] = $"Bearer {token.AccessToken}";
        return values;
    }

    private static Dictionary<string, string> VariableNames(string slug, IEnumerable<string> keys)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            var name = $"AUTOBOTS_MCP_{slug.ToUpperInvariant()}_{Normalize(key)}";
            var candidate = name;
            for (var number = 2; !used.Add(candidate); number++)
            {
                candidate = $"{name}_{number}";
            }

            result[key] = candidate;
        }

        return result;
    }

    private static string Normalize(string key)
    {
        var text = new StringBuilder();
        foreach (var c in key.ToUpperInvariant())
        {
            text.Append(c is >= 'A' and <= 'Z' or >= '0' and <= '9' ? c : '_');
        }

        return text.ToString();
    }

    private static string StampOf(Integration integration) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(integration.EncryptedConfig ?? ""))).ToLowerInvariant()[..16];

    private static List<string> TakenSlugs(IReadOnlyCollection<string> taken, string prefix) =>
        [.. taken.Select(t => t.StartsWith(prefix, StringComparison.Ordinal) ? t[prefix.Length..] : t).Where(s => s.Length > 0)];
}
