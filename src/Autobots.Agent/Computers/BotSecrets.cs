using Autobots.Data.Persistence;
using Autobots.Models;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Agent.Computers;

/// <summary>The secrets of a bot as shell commands get them. The values never go to the model.</summary>
public static class BotSecrets
{
    /// <summary>The names of the secrets, in ordinal order. It does not decrypt.</summary>
    public static async Task<List<string>> NamesAsync(AutobotsDbContext db, Guid botId, CancellationToken ct)
    {
        var names = await db.BotSecrets.Where(s => s.BotId == botId).Select(s => s.Name).ToListAsync(ct);
        // The ordinal order does not depend on the database collation.
        return [.. names.OrderBy(n => n, StringComparer.Ordinal)];
    }

    /// <summary>The decrypted values by name.</summary>
    public static async Task<Dictionary<string, string>> ValuesAsync(AutobotsDbContext db, SecretProtector protector, Guid botId, CancellationToken ct)
    {
        var values = new Dictionary<string, string>();
        foreach (var secret in await db.BotSecrets.Where(s => s.BotId == botId).ToListAsync(ct))
        {
            values[secret.Name] = protector.Unprotect(secret.EncryptedValue);
        }

        return values;
    }

    /// <summary>Replaces each value of 4 or more characters with [redacted]. A longer value goes first, so a value inside another value is not left half shown.</summary>
    public static string Redact(string text, IEnumerable<string> values)
    {
        foreach (var value in values.Where(v => v.Length >= 4).OrderByDescending(v => v.Length))
        {
            text = text.Replace(value, "[redacted]", StringComparison.Ordinal);
        }

        return text;
    }
}
