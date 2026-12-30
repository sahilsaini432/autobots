using System.Text;
using Autobots.Agent.Tools;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Autobots.Agent.Computers;

/// <summary>When a computer stops after no tool used it.</summary>
public sealed class ComputerOptions
{
    public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromMinutes(15);

    public TimeSpan CheckInterval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>A new bot with a computer gets it at once, not at its first tool call.</summary>
    public bool StartOnCreate { get; set; } = true;
}

/// <summary>A computer that is running and ready for a command.</summary>
public sealed record OpenComputer(ISandboxProvider Provider, string Handle, Guid ComputerId);

/// <summary>Finds the computer of a bot, makes it when it does not exist and starts it when it is stopped.</summary>
public sealed class ComputerService(AutobotsDbContext db, SandboxHost host, ComputerSetup setup)
{
    public async Task<OpenComputer> OpenAsync(Guid botId, CancellationToken cancellationToken)
    {
        if (host.Provider is null)
        {
            throw new ToolInputException("Computers are off on this server.");
        }

        var bot = await db.Bots.AsNoTracking().FirstAsync(b => b.Id == botId, cancellationToken);
        if (!bot.UsesComputer)
        {
            throw new ToolInputException("This bot has no computer.");
        }

        var wanted = await ProviderForSpaceAsync(bot.SpaceId, cancellationToken);
        var computer = bot.ComputerId is { } id ? await db.Computers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, cancellationToken) : null;

        // The space chose another provider after the bot got its private computer. The bot gets a new one there.
        if (computer is { Scope: "private" } && computer.Kind != wanted.Id)
        {
            await DeleteComputerAsync(computer, cancellationToken);
            computer = null;
        }

        if (computer is null)
        {
            var madeId = await MakePrivateAsync(bot, wanted, cancellationToken);
            computer = await db.Computers.AsNoTracking().FirstAsync(c => c.Id == madeId, cancellationToken);
        }

        var provider = host.Find(computer.Kind)
            ?? throw new ToolInputException($"This computer needs the {computer.Kind} provider, which is off on this server.");
        var computerId = computer.Id;
        var name = computer.ExternalId ?? await ClaimNameAsync(computer, bot, cancellationToken);

        // The idle stop reads this time. It is written before the start, so the stop cannot take a computer that is just in use.
        await db.Computers.Where(c => c.Id == computerId)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.LastUsedAt, DateTimeOffset.UtcNow).SetProperty(c => c.State, "running"), cancellationToken);
        string handle;
        try
        {
            handle = await provider.EnsureRunningAsync(
                computer.Scope == "private"
                    ? new SandboxSpec(computer.Id, computer.SpaceId, bot.Id, name, computer.Scope, bot.ComputerImage)
                    : new SandboxSpec(computer.Id, computer.SpaceId, null, name, computer.Scope),
                cancellationToken);
        }
        catch
        {
            await db.Computers.Where(c => c.Id == computerId)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.State, "stopped"), CancellationToken.None);
            throw;
        }

        if (computer.ExternalId != handle)
        {
            await db.Computers.Where(c => c.Id == computerId).ExecuteUpdateAsync(s => s.SetProperty(c => c.ExternalId, handle), cancellationToken);
        }

        await setup.ApplyAsync(provider, handle, computerId, cancellationToken);
        return new OpenComputer(provider, handle, computerId);
    }

    /// <summary>Applies the setup when the computer of a bot runs. A stopped computer gets its setup at its next start.</summary>
    public async Task SetupIfRunningAsync(Guid botId, CancellationToken cancellationToken)
    {
        var computer = await db.Bots.AsNoTracking().Where(b => b.Id == botId)
            .Join(db.Computers, b => b.ComputerId, c => c.Id, (b, c) => new { c.Id, c.Kind, c.State, c.ExternalId })
            .FirstOrDefaultAsync(cancellationToken);
        if (computer is not { State: "running", ExternalId: { } handle } || host.Find(computer.Kind) is not { } provider)
        {
            return;
        }

        await setup.ApplyAsync(provider, handle, computer.Id, cancellationToken);
    }

    /// <summary>The provider of new computers in a space: the choice of the space, or the default of the server.</summary>
    public async Task<ISandboxProvider> ProviderForSpaceAsync(Guid spaceId, CancellationToken cancellationToken)
    {
        var chosen = await db.Spaces.Where(s => s.Id == spaceId).Select(s => s.ComputerProvider).FirstOrDefaultAsync(cancellationToken);
        return host.Find(chosen) ?? host.Provider ?? throw new ToolInputException("Computers are off on this server.");
    }

    /// <summary>
    /// Deletes the private computer of a bot. The workspace stays, so a new computer of the same name gets it back.
    /// Returns false when the bot has no private computer. A team computer stays: other bots use it.
    /// </summary>
    public async Task<bool> DeleteAsync(Guid botId, CancellationToken cancellationToken)
    {
        var computer = await db.Bots.Where(b => b.Id == botId)
            .Join(db.Computers, b => b.ComputerId, c => c.Id, (b, c) => c)
            .AsNoTracking()
            .FirstOrDefaultAsync(cancellationToken);
        if (computer is not { Scope: "private" })
        {
            return false;
        }

        await DeleteComputerAsync(computer, cancellationToken);
        return true;
    }

    private async Task DeleteComputerAsync(Computer computer, CancellationToken cancellationToken)
    {
        if (computer.ExternalId is { } handle && host.Find(computer.Kind) is { } provider)
        {
            await provider.DeleteAsync(handle, cancellationToken);
        }

        // The foreign keys clear the computer of the bot and remove its screens and control lease.
        await db.Computers.Where(c => c.Id == computer.Id).ExecuteDeleteAsync(cancellationToken);
    }

    /// <summary>
    /// True when the computer of a bot runs, false when it is stopped or not made yet. Null when the bot has no computer
    /// or this server has no computers.
    /// </summary>
    public async Task<bool?> IsRunningAsync(Guid botId, CancellationToken cancellationToken)
    {
        var bot = await db.Bots.AsNoTracking().Where(b => b.Id == botId)
            .Select(b => new { b.UsesComputer, b.ComputerId })
            .FirstAsync(cancellationToken);
        if (host.Provider is null || !bot.UsesComputer)
        {
            return null;
        }

        return bot.ComputerId is { } id && await db.Computers.AnyAsync(c => c.Id == id && c.State == "running", cancellationToken);
    }

    /// <summary>
    /// Stops the computer of a bot, as the idle stop does. The workspace stays, and the next tool call or start makes it run again.
    /// A computer that is already stopped stays as it is.
    /// </summary>
    public async Task StopAsync(Guid botId, CancellationToken cancellationToken)
    {
        var computer = await db.Bots.Where(b => b.Id == botId)
            .Join(db.Computers, b => b.ComputerId, c => c.Id, (b, c) => c)
            .AsNoTracking()
            .FirstOrDefaultAsync(cancellationToken);
        if (computer?.ExternalId is not { } handle || host.Find(computer.Kind) is not { } provider)
        {
            return;
        }

        var claimed = await db.Computers.Where(c => c.Id == computer.Id && c.State == "running")
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.State, "stopped"), cancellationToken);
        if (claimed == 1)
        {
            await provider.StopAsync(handle, cancellationToken);
        }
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

    /// <summary>The container name that shows the bot: <c>autobots-&lt;bot-slug&gt;</c>, or <c>autobots-team</c>.</summary>
    public static string NameOf(Computer computer, Bot bot) =>
        $"autobots-{(computer.Scope == "team" ? "team" : Slug(bot.Name))}";

    /// <summary>
    /// Saves the container name of a computer before its container starts. A name in use by another computer gets
    /// a number: <c>autobots-helper-2</c>. Two calls at the same time end with the same name, because only one update takes effect.
    /// </summary>
    private async Task<string> ClaimNameAsync(Computer computer, Bot bot, CancellationToken cancellationToken)
    {
        var baseName = NameOf(computer, bot);
        for (var number = 1; ; number++)
        {
            var name = number == 1 ? baseName : $"{baseName}-{number}";
            try
            {
                var claimed = await db.Computers.Where(c => c.Id == computer.Id && c.ExternalId == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(c => c.ExternalId, name), cancellationToken);
                return claimed == 1
                    ? name
                    : await db.Computers.Where(c => c.Id == computer.Id).Select(c => c.ExternalId!).FirstAsync(cancellationToken);
            }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
            {
            }
        }
    }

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
