using System.Text.RegularExpressions;
using Autobots.Auth;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Autobots.Models;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Api.Bots;

public sealed record BotSecretDto(string Name, DateTimeOffset CreatedAt);

public sealed record BotSecretRequest(string? Value);

/// <summary>The secrets of a bot. Shell commands of the bot get them as environment variables. The API never returns a value.</summary>
internal sealed partial class BotSecretService(AutobotsDbContext db, SecretProtector protector)
{
    public const int MaxSecrets = 50;
    public const int MaxValue = 8192;

    private static readonly string[] ComputerNames = ["PATH", "HOME", "USER", "SHELL", "PWD", "OLDPWD", "LANG", "TERM", "HOSTNAME", "TRACEPARENT"];

    [GeneratedRegex("^[A-Z][A-Z0-9_]{0,63}$")]
    private static partial Regex Name();

    public async Task<List<BotSecretDto>> ListAsync(Guid spaceId, Guid botId, CancellationToken ct)
    {
        await RequireBotAsync(spaceId, botId, ct);
        var secrets = await db.BotSecrets.Where(s => s.BotId == botId).ToListAsync(ct);
        // A bot holds few secrets, so the ordinal order runs here and does not depend on the database collation.
        return [.. secrets.OrderBy(s => s.Name, StringComparer.Ordinal).Select(s => new BotSecretDto(s.Name, s.CreatedAt))];
    }

    public async Task<BotSecretDto> SetAsync(Guid spaceId, Guid botId, string name, BotSecretRequest request, CancellationToken ct)
    {
        await RequireBotAsync(spaceId, botId, ct);
        ValidName(name);
        var value = request.Value?.Trim() ?? "";
        if (value.Length == 0)
        {
            throw new InvalidRequestException("The value is empty.");
        }

        if (value.Length > MaxValue)
        {
            throw new InvalidRequestException($"The value is too long. The limit is {MaxValue} characters.");
        }

        var secret = await db.BotSecrets.FirstOrDefaultAsync(s => s.BotId == botId && s.Name == name, ct);
        if (secret is null)
        {
            if (await db.BotSecrets.CountAsync(s => s.BotId == botId, ct) >= MaxSecrets)
            {
                throw new ConflictException($"A bot can have at most {MaxSecrets} secrets.");
            }

            secret = new BotSecret { BotId = botId, Name = name, EncryptedValue = protector.Protect(value) };
            db.BotSecrets.Add(secret);
        }
        else
        {
            secret.EncryptedValue = protector.Protect(value);
        }

        secret.CreatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return new BotSecretDto(secret.Name, secret.CreatedAt);
    }

    public async Task DeleteAsync(Guid spaceId, Guid botId, string name, CancellationToken ct)
    {
        await RequireBotAsync(spaceId, botId, ct);
        var secret = await db.BotSecrets.FirstOrDefaultAsync(s => s.BotId == botId && s.Name == name, ct)
            ?? throw new NotFoundException("This secret does not exist.");
        db.BotSecrets.Remove(secret);
        await db.SaveChangesAsync(ct);
    }

    private async Task RequireBotAsync(Guid spaceId, Guid botId, CancellationToken ct)
    {
        if (!await db.Bots.AnyAsync(b => b.Id == botId && b.SpaceId == spaceId && b.ArchivedAt == null, ct))
        {
            throw new NotFoundException("This bot does not exist.");
        }
    }

    private static void ValidName(string name)
    {
        if (!Name().IsMatch(name))
        {
            throw new InvalidRequestException("A secret name uses capital letters, digits and _, and starts with a letter. Example: GITHUB_TOKEN.");
        }

        if (ComputerNames.Contains(name) || name.StartsWith("LD_", StringComparison.Ordinal))
        {
            throw new InvalidRequestException("This name is used by the computer. Pick another name.");
        }
    }
}
