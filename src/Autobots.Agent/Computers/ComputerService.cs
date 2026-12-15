using System.Text;
using Autobots.Agent.Tools;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Agent.Computers;

/// <summary>The provider of the process, or null when computers are off. The host sets <c>Sandbox:Provider</c>.</summary>
public sealed record SandboxHost(ISandboxProvider? Provider);

/// <summary>When a computer stops after no tool used it.</summary>
public sealed class ComputerOptions
{
    public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromMinutes(15);

    public TimeSpan CheckInterval { get; set; } = TimeSpan.FromMinutes(1);
}

/// <summary>A computer that is running and ready for a command.</summary>
public sealed record OpenComputer(ISandboxProvider Provider, string Handle, Guid ComputerId);

/// <summary>Finds the computer of a bot, makes it when it does not exist and starts it when it is stopped.</summary>
public sealed class ComputerService(AutobotsDbContext db, SandboxHost host)
{
    public async Task<OpenComputer> OpenAsync(Guid botId, CancellationToken cancellationToken)
    {
        var provider = host.Provider ?? throw new ToolInputException("Computers are off on this server.");
        var bot = await db.Bots.AsNoTracking().FirstAsync(b => b.Id == botId, cancellationToken);
        var computerId = bot.ComputerId ?? await MakePrivateAsync(bot, provider, cancellationToken);
        var computer = await db.Computers.AsNoTracking().FirstAsync(c => c.Id == computerId, cancellationToken);
        if (computer.Kind != provider.Id)
        {
            throw new ToolInputException($"This computer needs the {computer.Kind} provider.");
        }

        // The idle stop reads this time. It is written before the start, so the stop cannot take a computer that is just in use.
        await db.Computers.Where(c => c.Id == computerId)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.LastUsedAt, DateTimeOffset.UtcNow).SetProperty(c => c.State, "running"), cancellationToken);
        var handle = await provider.EnsureRunningAsync(
            new SandboxSpec(computer.Id, computer.SpaceId, computer.Scope == "private" ? bot.Id : null, computer.ExternalId ?? NameOf(computer, bot), computer.Scope),
            cancellationToken);
        if (computer.ExternalId != handle)
        {
            await db.Computers.Where(c => c.Id == computerId).ExecuteUpdateAsync(s => s.SetProperty(c => c.ExternalId, handle), cancellationToken);
        }

        return new OpenComputer(provider, handle, computerId);
    }

    /// <summary>Marks the use of a computer after a command ended.</summary>
    public Task TouchAsync(Guid computerId, CancellationToken cancellationToken) =>
        db.Computers.Where(c => c.Id == computerId).ExecuteUpdateAsync(s => s.SetProperty(c => c.LastUsedAt, DateTimeOffset.UtcNow), cancellationToken);

    /// <summary>
    /// Makes a private computer for a bot that has none. Two calls at the same time make two rows, but the update
    /// takes effect only for the first. The second removes its own row and uses the winner.
    /// </summary>
    private async Task<Guid> MakePrivateAsync(Bot bot, ISandboxProvider provider, CancellationToken cancellationToken)
    {
        var computer = new Computer { SpaceId = bot.SpaceId, Kind = provider.Id, Scope = "private" };
        db.Computers.Add(computer);
        await db.SaveChangesAsync(cancellationToken);
        var changed = await db.Bots.Where(b => b.Id == bot.Id && b.ComputerId == null)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.ComputerId, computer.Id), cancellationToken);
        if (changed == 1)
        {
            return computer.Id;
        }

        await db.Computers.Where(c => c.Id == computer.Id).ExecuteDeleteAsync(cancellationToken);
        return await db.Bots.Where(b => b.Id == bot.Id).Select(b => b.ComputerId!.Value).FirstAsync(cancellationToken);
    }

    /// <summary>A name that shows the bot in the Aspire dashboard: <c>sandbox-&lt;bot-slug&gt;-&lt;id&gt;</c>.</summary>
    public static string NameOf(Computer computer, Bot bot) =>
        $"sandbox-{(computer.Scope == "team" ? "team" : Slug(bot.Name))}-{computer.Id.ToString("N")[..8]}";

    public static string Slug(string name)
    {
        var text = new StringBuilder();
        foreach (var c in name.ToLowerInvariant())
        {
            if (c is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                text.Append(c);
            }
            else if (text.Length > 0 && text[^1] != '-')
            {
                text.Append('-');
            }
        }

        var slug = text.ToString().Trim('-');
        slug = slug.Length > 24 ? slug[..24].TrimEnd('-') : slug;
        return slug.Length == 0 ? "bot" : slug;
    }
}
