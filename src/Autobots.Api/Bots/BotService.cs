using Autobots.Agent.Computers;
using Autobots.Agent.Pages;
using Autobots.Api.Chats;
using Autobots.Api.Computers;
using Autobots.Auth;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Autobots.Data.Storage;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Api.Bots;

/// <param name="ComputerRunning">True when the computer of the bot runs. Null when the bot has no computer or the server has no computers.</param>
public sealed record BotDto(
    string Id,
    string Name,
    string Description,
    string Instructions,
    string Color,
    string? ModelConnectionId,
    string? ModelId,
    string? ThinkingLevel,
    string? ComputerId,
    bool UsesComputer,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    bool? ComputerRunning,
    string? ComputerImage);

/// <summary>
/// The full settings of a bot. A save replaces all fields, so a null value clears the choice.
/// <c>UsesComputer</c> is an exception: a new bot has no computer when it is null, and an update keeps the value.
/// <c>ComputerImage</c> is another: only a new bot can choose it, and null means the default image of the server.
/// </summary>
public sealed record BotRequest(
    string? Name,
    string? Description,
    string? Instructions,
    string? Color,
    Guid? ModelConnectionId,
    string? ModelId,
    string? ThinkingLevel,
    Guid? ComputerId,
    bool? UsesComputer = null,
    string? ComputerImage = null);

internal sealed class BotService(AutobotsDbContext db, ComputerService computers, ComputerStarter starter, SandboxHost host, IObjectStore store, AttachmentStore files, ISignalPublisher signals)
{
    public const int MaxName = 80;
    public const int MaxDescription = 500;
    public const int MaxInstructions = 20000;
    public const int MaxColor = 32;
    public static readonly string[] ThinkingLevels = ["low", "medium", "high"];

    public async Task<List<BotDto>> ListAsync(Guid spaceId, CancellationToken ct)
    {
        var bots = await db.Bots
            .Where(b => b.SpaceId == spaceId && b.ArchivedAt == null)
            .OrderBy(b => b.Name).ThenBy(b => b.CreatedAt)
            .ToListAsync(ct);
        var running = await RunningComputersAsync(spaceId, ct);
        return bots.Select(b => ToDto(b, running)).ToList();
    }

    public async Task<BotDto> GetAsync(Guid spaceId, Guid botId, CancellationToken ct) =>
        ToDto(await FindAsync(spaceId, botId, ct), await RunningComputersAsync(spaceId, ct));

    public async Task<BotDto> CreateAsync(Guid spaceId, Guid accountId, BotRequest request, CancellationToken ct)
    {
        var bot = new Bot { SpaceId = spaceId, Name = ValidName(request.Name), UsesComputer = request.UsesComputer ?? false };
        if (bot.UsesComputer && !string.IsNullOrWhiteSpace(request.ComputerImage))
        {
            bot.ComputerImage = host.Provider is not null
                && (await computers.ProviderForSpaceAsync(spaceId, ct)).Images.Contains(request.ComputerImage)
                    ? request.ComputerImage
                    : throw new InvalidRequestException("This server does not offer this computer image.");
        }

        await ApplyAsync(bot, accountId, request, ct);
        db.Bots.Add(bot);
        await db.SaveChangesAsync(ct);
        var dto = ToDto(bot, await RunningComputersAsync(spaceId, ct));
        if (bot.UsesComputer)
        {
            starter.Start(bot.Id);
        }

        return dto;
    }

    public async Task<BotDto> UpdateAsync(Guid spaceId, Guid accountId, Guid botId, BotRequest request, CancellationToken ct)
    {
        var bot = await FindAsync(spaceId, botId, ct);
        if (!string.IsNullOrWhiteSpace(request.ComputerImage) && request.ComputerImage != bot.ComputerImage)
        {
            throw new InvalidRequestException("The computer image of a bot cannot change. Create a new bot to use another image.");
        }

        bot.Name = ValidName(request.Name);
        bot.UsesComputer = request.UsesComputer ?? bot.UsesComputer;
        await ApplyAsync(bot, accountId, request, ct);
        bot.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return ToDto(bot, await RunningComputersAsync(spaceId, ct));
    }

    /// <summary>
    /// Deletes a bot with its chats, files, pages, memory, routines and its own computer. A team computer stays.
    /// The computer goes first: when it fails, the bot stays and the person can try again. Archived bots can be deleted too.
    /// </summary>
    public async Task DeleteAsync(Guid spaceId, Guid botId, CancellationToken ct)
    {
        var bot = await db.Bots.FirstOrDefaultAsync(b => b.Id == botId && b.SpaceId == spaceId, ct)
            ?? throw new NotFoundException("This bot does not exist.");
        await computers.DeleteAsync(botId, ct);

        var keys = await (from a in db.Attachments
                          join m in db.Messages on a.MessageId equals m.Id
                          join t in db.Threads on m.ThreadId equals t.Id
                          where t.BotId == botId
                          select a.StorageKey).ToListAsync(ct);
        var accounts = await db.Threads.Where(t => t.BotId == botId).Select(t => t.AccountId).Distinct().ToListAsync(ct);
        foreach (var pageId in await db.Pages.Where(p => p.BotId == botId).Select(p => p.Id).ToListAsync(ct))
        {
            await PageStore.DeleteAsync(db, store, pageId, ct);
        }

        db.Bots.Remove(bot);
        await db.SaveChangesAsync(ct);
        await files.DeleteQuietlyAsync(keys);
        foreach (var accountId in accounts)
        {
            await signals.PublishAsync(ChatTopics.Threads(spaceId, accountId), ct);
        }
    }

    private async Task<Bot> FindAsync(Guid spaceId, Guid botId, CancellationToken ct) =>
        await db.Bots.FirstOrDefaultAsync(b => b.Id == botId && b.SpaceId == spaceId && b.ArchivedAt == null, ct)
        ?? throw new NotFoundException("This bot does not exist.");

    private async Task ApplyAsync(Bot bot, Guid accountId, BotRequest request, CancellationToken ct)
    {
        bot.Description = Limited(request.Description, MaxDescription, "The description");
        bot.Instructions = Limited(request.Instructions, MaxInstructions, "The instructions");
        bot.Color = Limited(request.Color, MaxColor, "The color");

        var level = request.ThinkingLevel?.Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(level) && !ThinkingLevels.Contains(level))
        {
            throw new InvalidRequestException("The thinking level must be low, medium or high.");
        }

        // A member may only pick a connection of the space or of their own account. The bot may keep an old choice
        // when another member saves the bot without touching the model fields.
        if (request.ModelConnectionId is { } connectionId && connectionId != bot.ModelConnectionId
            && !await db.ModelConnections.AnyAsync(c => c.Id == connectionId
                && (c.AccountId == accountId || c.SpaceId == bot.SpaceId), ct))
        {
            throw new InvalidRequestException("Choose one of your own model connections.");
        }

        if (request.ModelConnectionId is not null && string.IsNullOrWhiteSpace(request.ModelId))
        {
            throw new InvalidRequestException("Choose a model for this bot.");
        }

        if (request.ComputerId is { } computerId
            && !await db.Computers.AnyAsync(c => c.Id == computerId && c.SpaceId == bot.SpaceId, ct))
        {
            throw new InvalidRequestException("This computer is not in the space.");
        }

        bot.ModelConnectionId = request.ModelConnectionId;
        bot.ModelId = request.ModelConnectionId is null ? null : request.ModelId!.Trim();
        bot.ThinkingLevel = string.IsNullOrEmpty(level) ? null : level;
        bot.ComputerId = request.ComputerId;
    }

    private static string ValidName(string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            throw new InvalidRequestException("A bot needs a name.");
        }

        return trimmed.Length <= MaxName ? trimmed : throw new InvalidRequestException($"The name has at most {MaxName} characters.");
    }

    private static string Limited(string? value, int max, string label)
    {
        var trimmed = value?.Trim() ?? "";
        return trimmed.Length <= max ? trimmed : throw new InvalidRequestException($"{label} has at most {max} characters.");
    }

    private async Task<HashSet<Guid>> RunningComputersAsync(Guid spaceId, CancellationToken ct) =>
        [.. await db.Computers.Where(c => c.SpaceId == spaceId && c.State == "running").Select(c => c.Id).ToListAsync(ct)];

    private BotDto ToDto(Bot b, HashSet<Guid> runningComputers) => new(
        b.Id.ToString(), b.Name, b.Description, b.Instructions, b.Color,
        b.ModelConnectionId?.ToString(), b.ModelId, b.ThinkingLevel, b.ComputerId?.ToString(), b.UsesComputer, b.CreatedAt, b.UpdatedAt,
        host.Provider is null || !b.UsesComputer ? null : b.ComputerId is { } id && runningComputers.Contains(id),
        b.ComputerImage);
}
