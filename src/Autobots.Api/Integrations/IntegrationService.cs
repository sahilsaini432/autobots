using Autobots.Agent.Computers;
using Autobots.Agent.Integrations;
using Autobots.Auth;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Autobots.Models;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json.Linq;

namespace Autobots.Api.Integrations;

/// <summary>An integration as the client sees it. It has no secret value: only the names of the headers.</summary>
public sealed record IntegrationDto(
    string Id, string Name, string Transport, string? Url, string? Command, IReadOnlyList<string> HeaderNames, bool Authorized, IReadOnlyList<string> BotIds, DateTimeOffset CreatedAt);

public sealed record BotIntegrationDto(string Id, string Name, string Transport, bool Attached);

public sealed record CatalogIntegrationDto(string Id, string Name, string Description, string Transport, string? Url);

/// <param name="CatalogId">Fills the fields from the catalog. A field in the request replaces the catalog value.</param>
public sealed record IntegrationRequest(
    string? CatalogId,
    string? Name,
    string? Transport,
    string? Url,
    string? Command,
    List<string>? Args,
    Dictionary<string, string>? Env,
    Dictionary<string, string>? Headers,
    string? OAuthClientId = null,
    string? OAuthClientSecret = null);

public sealed record TestResultDto(string Status, string? AuthorizationUrl, IReadOnlyList<string> Tools, string? Error);

public sealed record OAuthCompleteRequest(string? Code);

internal sealed class IntegrationService(AutobotsDbContext db, SecretProtector protector, McpConnections connections, ApiSources apiSources, McpOptions options, SandboxHost host, ComputerService computers, ComputerMcp computerMcp)
{
    public const int MaxName = 80;
    public const int MaxPairs = 20;
    public const int MaxValue = 2000;

    public IReadOnlyList<CatalogIntegrationDto> Catalog() =>
        [.. IntegrationCatalog.All
            .Where(i => i.Transport != IntegrationCatalog.Stdio || options.AllowStdio)
            .Select(i => new CatalogIntegrationDto(i.Id, i.Name, i.Description, i.Transport, i.Url))];

    public async Task<List<IntegrationDto>> ListAsync(Guid spaceId, CancellationToken ct)
    {
        var rows = await db.Integrations.AsNoTracking().Where(i => i.SpaceId == spaceId).OrderBy(i => i.Name).ThenBy(i => i.Id).ToListAsync(ct);
        var attached = await db.BotIntegrations.Where(b => db.Integrations.Any(i => i.Id == b.IntegrationId && i.SpaceId == spaceId)).ToListAsync(ct);
        return [.. rows.Select(i => ToDto(i, [.. attached.Where(a => a.IntegrationId == i.Id).Select(a => a.BotId.ToString())]))];
    }

    public async Task<IntegrationDto> CreateAsync(Guid spaceId, IntegrationRequest request, CancellationToken ct)
    {
        var catalog = request.CatalogId is null ? null : IntegrationCatalog.Find(request.CatalogId) ?? throw new InvalidRequestException("This integration is not in the catalog.");
        var name = (request.Name ?? catalog?.Name)?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > MaxName)
        {
            throw new InvalidRequestException($"An integration needs a name of 1 to {MaxName} characters.");
        }

        var transport = (request.Transport ?? catalog?.Transport)?.Trim().ToLowerInvariant();
        var config = new McpServerConfig();
        string? url = null;
        switch (transport)
        {
            case IntegrationCatalog.Http:
                url = ValidUrl(request.Url ?? catalog?.Url);
                config.Headers = Pairs(request.Headers, "headers");
                config.OAuth = OAuthClient(request);
                break;
            case IntegrationCatalog.OpenApi or IntegrationCatalog.GraphQl:
                url = ValidUrl(request.Url ?? catalog?.Url);
                config.Headers = Pairs(request.Headers, "headers");
                break;
            case IntegrationCatalog.Stdio:
                if (!options.AllowStdio)
                {
                    throw new InvalidRequestException("This server does not run local MCP programs.");
                }

                config = LocalConfig(request, catalog);
                break;
            case IntegrationCatalog.Computer:
                if (host.Provider is null)
                {
                    throw new InvalidRequestException("Computers are off on this server.");
                }

                config = LocalConfig(request, catalog);
                break;
            default:
                throw new InvalidRequestException("The transport must be http, stdio, computer, openapi or graphql.");
        }

        if (await db.Integrations.AnyAsync(i => i.SpaceId == spaceId && EF.Functions.ILike(i.Name, LikePattern.Escape(name)), ct))
        {
            throw new ConflictException("An integration with this name exists.");
        }

        var integration = new Integration { SpaceId = spaceId, Name = name, Transport = transport, Url = url };
        config.Write(integration, protector);
        db.Integrations.Add(integration);
        await db.SaveChangesAsync(ct);
        return ToDto(integration, []);
    }

    public async Task DeleteAsync(Guid spaceId, Guid integrationId, CancellationToken ct)
    {
        var integration = await FindAsync(spaceId, integrationId, ct);
        db.Integrations.Remove(integration);
        await db.SaveChangesAsync(ct);
        await connections.CloseAsync(integrationId);
        apiSources.Forget(integrationId);
    }

    public async Task<TestResultDto> TestAsync(Guid spaceId, Guid integrationId, CancellationToken ct)
    {
        var integration = await FindAsync(spaceId, integrationId, ct);
        if (integration.Transport == IntegrationCatalog.Computer)
        {
            return await TestComputerAsync(spaceId, integration, ct);
        }

        var result = ApiSources.IsApiTransport(integration.Transport)
            ? await apiSources.TestAsync(integrationId, integration.Name, ct)
            : await connections.TestAsync(integrationId, ct);
        return new TestResultDto(result.Status, result.AuthorizationUrl?.ToString(), result.Tools ?? [], result.Error);
    }

    private async Task<TestResultDto> TestComputerAsync(Guid spaceId, Integration integration, CancellationToken ct)
    {
        var botId = await db.BotIntegrations.AsNoTracking()
            .Where(b => b.IntegrationId == integration.Id)
            .Join(db.Bots, b => b.BotId, bot => bot.Id, (_, bot) => bot)
            .Where(bot => bot.SpaceId == spaceId && bot.ArchivedAt == null && bot.UsesComputer)
            .OrderBy(bot => bot.Name).ThenBy(bot => bot.Id)
            .Select(bot => bot.Id)
            .FirstOrDefaultAsync(ct);
        if (botId == default)
        {
            return new TestResultDto("error", null, [], "Give this server to a bot that has a computer first.");
        }

        try
        {
            var computer = await computers.OpenAsync(botId, ct);
            var tools = await computerMcp.ListAsync(computer, integration, ct);
            return new TestResultDto("ok", null, [.. tools.OfType<JObject>().Select(t => (string?)t["name"] ?? "").Where(name => name.Length > 0)], null);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new TestResultDto("error", null, [], e.Message);
        }
    }

    public async Task CompleteOAuthAsync(Guid spaceId, Guid integrationId, OAuthCompleteRequest request, CancellationToken ct)
    {
        await FindAsync(spaceId, integrationId, ct);
        if (string.IsNullOrWhiteSpace(request.Code))
        {
            throw new InvalidRequestException("The code is missing.");
        }

        connections.CompleteOAuth(integrationId, request.Code);
        var botIds = await db.BotIntegrations.AsNoTracking()
            .Where(b => b.IntegrationId == integrationId)
            .Join(db.Bots, b => b.BotId, bot => bot.Id, (_, bot) => bot)
            .Where(bot => bot.SpaceId == spaceId && bot.ArchivedAt == null)
            .Select(bot => bot.Id)
            .ToListAsync(ct);
        foreach (var bot in botIds)
        {
            await SetupQuietlyAsync(bot, ct);
        }
    }

    public async Task<List<BotIntegrationDto>> ForBotAsync(Guid spaceId, Guid botId, CancellationToken ct)
    {
        await RequireBotAsync(spaceId, botId, ct);
        var attached = await db.BotIntegrations.Where(b => b.BotId == botId).Select(b => b.IntegrationId).ToListAsync(ct);
        var rows = await db.Integrations.AsNoTracking().Where(i => i.SpaceId == spaceId).OrderBy(i => i.Name).ThenBy(i => i.Id).ToListAsync(ct);
        return [.. rows.Select(i => new BotIntegrationDto(i.Id.ToString(), i.Name, i.Transport, attached.Contains(i.Id)))];
    }

    /// <summary>Attaching twice is safe.</summary>
    public async Task AttachAsync(Guid spaceId, Guid botId, Guid integrationId, CancellationToken ct)
    {
        await RequireBotAsync(spaceId, botId, ct);
        var integration = await FindAsync(spaceId, integrationId, ct);
        if (integration.Transport == IntegrationCatalog.Computer
            && !await db.Bots.AsNoTracking().Where(b => b.Id == botId).Select(b => b.UsesComputer).FirstOrDefaultAsync(ct))
        {
            throw new InvalidRequestException("This server runs on the computer of the bot. Turn on the computer of the bot first.");
        }

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO bot_integrations (bot_id, integration_id) VALUES ({botId}, {integrationId}) ON CONFLICT DO NOTHING", ct);
        await SetupQuietlyAsync(botId, ct);
    }

    public async Task DetachAsync(Guid spaceId, Guid botId, Guid integrationId, CancellationToken ct)
    {
        await RequireBotAsync(spaceId, botId, ct);
        await db.BotIntegrations.Where(b => b.BotId == botId && b.IntegrationId == integrationId).ExecuteDeleteAsync(ct);
        await SetupQuietlyAsync(botId, ct);
    }

    private async Task SetupQuietlyAsync(Guid botId, CancellationToken ct)
    {
        try
        {
            await computers.SetupIfRunningAsync(botId, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
        }
    }

    private async Task<Integration> FindAsync(Guid spaceId, Guid integrationId, CancellationToken ct) =>
        await db.Integrations.FirstOrDefaultAsync(i => i.Id == integrationId && i.SpaceId == spaceId, ct)
        ?? throw new NotFoundException("This integration does not exist.");

    private async Task RequireBotAsync(Guid spaceId, Guid botId, CancellationToken ct)
    {
        if (!await db.Bots.AnyAsync(b => b.Id == botId && b.SpaceId == spaceId && b.ArchivedAt == null, ct))
        {
            throw new NotFoundException("This bot does not exist.");
        }
    }

    private static McpServerConfig LocalConfig(IntegrationRequest request, CatalogIntegration? catalog)
    {
        var config = new McpServerConfig();
        config.Command = (request.Command ?? catalog?.Command)?.Trim();
        if (string.IsNullOrEmpty(config.Command) || config.Command.Length > MaxValue)
        {
            throw new InvalidRequestException("A local MCP server needs a command.");
        }

        config.Args = [.. request.Args ?? [.. catalog?.Args ?? []]];
        if (config.Args.Count > MaxPairs || config.Args.Any(a => a.Length > MaxValue))
        {
            throw new InvalidRequestException("Too many arguments, or an argument is too long.");
        }

        config.Env = Pairs(request.Env, "environment");
        return config;
    }

    private static string ValidUrl(string? text)
    {
        if (!Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || text!.Length > MaxValue)
        {
            throw new InvalidRequestException("The address must be a http or https URL.");
        }

        return uri.ToString();
    }

    /// <summary>A server that does not support dynamic client registration needs the id, and maybe the secret, of an app that the person made there.</summary>
    private static McpOAuthState? OAuthClient(IntegrationRequest request)
    {
        var id = request.OAuthClientId?.Trim();
        var secret = request.OAuthClientSecret?.Trim();
        if (string.IsNullOrEmpty(id))
        {
            return string.IsNullOrEmpty(secret) ? null : throw new InvalidRequestException("A client secret needs a client id.");
        }

        if (id.Length > MaxValue || secret?.Length > MaxValue)
        {
            throw new InvalidRequestException("The OAuth client id or secret is too long.");
        }

        return new McpOAuthState { ClientId = id, ClientSecret = string.IsNullOrEmpty(secret) ? null : secret };
    }

    private static Dictionary<string, string> Pairs(Dictionary<string, string>? pairs, string label)
    {
        pairs ??= [];
        if (pairs.Count > MaxPairs || pairs.Any(p => p.Key.Length is 0 or > 200 || p.Value.Length > MaxValue || p.Key.Any(char.IsWhiteSpace) || p.Key.Contains('=')))
        {
            throw new InvalidRequestException($"The {label} are not valid: at most {MaxPairs}, and a name has no space or '='.");
        }

        return pairs;
    }

    private IntegrationDto ToDto(Integration i, IReadOnlyList<string> botIds)
    {
        var config = McpServerConfig.Read(i, protector);
        return new IntegrationDto(i.Id.ToString(), i.Name, i.Transport, i.Url, config.Command, [.. config.Headers.Keys], config.OAuth?.Token is not null, botIds, i.CreatedAt);
    }
}
