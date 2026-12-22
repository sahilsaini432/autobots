using System.Text;
using System.Text.RegularExpressions;
using Autobots.Agent.Computers;
using Autobots.Agent.Tools;
using Autobots.Auth;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Autobots.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;

namespace Autobots.Agent.Integrations;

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

public sealed partial class IntegrationService(AutobotsDbContext db, SecretProtector protector, McpConnections connections, ApiSources apiSources, McpOptions options, SandboxHost host, ComputerService computers, ComputerMcp computerMcp, WebToolOptions web, ILogger<IntegrationService> logger)
{
    public const int MaxName = 80;
    public const int MaxPairs = 20;
    public const int MaxValue = 2000;

    [GeneratedRegex("^[A-Z][A-Z0-9_]{0,63}$")]
    private static partial Regex SecretName();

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

    /// <summary>
    /// Installs a server for a bot from one source and tests it before attaching. A <c>library_name</c> only attaches an
    /// integration of the space. The header and environment values are names of secrets of the bot, never values.
    /// </summary>
    public async Task<string> InstallAsync(Guid spaceId, Guid botId, Guid accountId, JObject arguments, CancellationToken ct)
    {
        var role = await db.SpaceMembers.AsNoTracking()
            .Where(m => m.SpaceId == spaceId && m.AccountId == accountId)
            .Select(m => m.Role).FirstOrDefaultAsync(ct);
        if (Autobots.Auth.Spaces.SpaceRoles.Rank(role) < Autobots.Auth.Spaces.SpaceRoles.Rank(Autobots.Auth.Spaces.SpaceRoles.Admin))
        {
            throw new InvalidRequestException("Only an admin of the space can add an MCP server.");
        }

        var libraryName = Text(arguments["library_name"]);
        var catalogId = Text(arguments["catalog_id"]);
        var url = Text(arguments["url"]);
        var command = Text(arguments["command"]);
        if (new[] { libraryName, catalogId, url, command }.Count(v => v is not null) != 1)
        {
            throw new InvalidRequestException("Give exactly one of library_name, catalog_id, url, or command.");
        }

        if (libraryName is not null)
        {
            return await InstallLibraryAsync(spaceId, botId, libraryName, ct);
        }

        var headersRaw = ObjectPairs(arguments["headers"], "headers");
        var envRaw = ObjectPairs(arguments["env"], "environment variables");
        var args = TextList(arguments["args"]);
        var catalog = catalogId is not null
            ? IntegrationCatalog.Find(catalogId) ?? throw new InvalidRequestException("This integration is not in the catalog.")
            : null;
        var isComputer = command is not null || catalog?.Transport == IntegrationCatalog.Stdio;
        if (headersRaw.Count > 0 && url is null && catalog?.Transport != IntegrationCatalog.Http)
        {
            throw new InvalidRequestException("Headers need a url or a catalog_id of a remote server.");
        }

        if (envRaw.Count > 0 && command is null && catalog?.Command is null)
        {
            throw new InvalidRequestException("Environment variables need a command.");
        }

        if (args is not null && command is null && catalog?.Command is null)
        {
            throw new InvalidRequestException("Arguments need a command.");
        }

        if (url is not null)
        {
            ValidateHttpsUrl(url);
        }

        Dictionary<string, string> headers = [];
        Dictionary<string, string> env = [];
        if (headersRaw.Count > 0 || envRaw.Count > 0)
        {
            var values = await BotSecrets.ValuesAsync(db, protector, botId, ct);
            foreach (var (header, raw) in headersRaw)
            {
                var parts = raw.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length is not (1 or 2) || (parts.Length == 2 && (parts[0].Length is 0 or > 20 || parts[0].Any(c => !char.IsLetter(c)))))
                {
                    throw new InvalidRequestException("Give the name of a secret, not its value.");
                }

                var value = ResolveSecret(parts[^1], values, botId);
                headers[header] = parts.Length == 1 ? value : string.Join(' ', parts[..^1]) + " " + value;
            }

            foreach (var (name, raw) in envRaw)
            {
                env[name] = ResolveSecret(raw.Trim(), values, botId);
            }
        }

        if (isComputer && !await UsesComputerAsync(botId, ct))
        {
            throw new InvalidRequestException("This server runs on the computer of the bot. Turn on the computer of the bot first.");
        }

        IntegrationRequest request;
        if (catalog?.Transport == IntegrationCatalog.Stdio)
        {
            request = new(null, Text(arguments["name"]) ?? catalog.Name, IntegrationCatalog.Computer, null,
                command ?? catalog.Command, args ?? [.. catalog.Args ?? []], env, null);
        }
        else if (url is not null)
        {
            request = new(null, Text(arguments["name"]), IntegrationCatalog.Http, url, null, null, null, headers.Count > 0 ? headers : null);
        }
        else if (command is not null)
        {
            request = new(null, Text(arguments["name"]), IntegrationCatalog.Computer, null, command, args ?? [], env, null);
        }
        else
        {
            request = new(catalogId, Text(arguments["name"]), null, null, null, null, null, headers.Count > 0 ? headers : null);
        }

        var created = await CreateAsync(spaceId, request, ct);
        var integrationId = Guid.Parse(created.Id);
        IReadOnlyList<string> tools;
        var needsAuth = false;
        try
        {
            if (isComputer)
            {
                var integration = await db.Integrations.AsNoTracking().FirstAsync(i => i.Id == integrationId, ct);
                var computer = await computers.OpenAsync(botId, ct);
                var listed = await computerMcp.ListAsync(computer, integration, ct);
                tools = [.. listed.OfType<JObject>().Select(t => (string?)t["name"] ?? "").Where(name => name.Length > 0)];
            }
            else
            {
                var result = await connections.TestAsync(integrationId, ct);
                if (result.Status == "needs-auth")
                {
                    needsAuth = true;
                    tools = [];
                }
                else if (result.Status != "ok")
                {
                    throw new InvalidRequestException(result.Error ?? "The server did not answer.");
                }
                else
                {
                    tools = result.Tools ?? [];
                }
            }

            await AttachAsync(spaceId, botId, integrationId, ct);
        }
        catch (OperationCanceledException)
        {
            await RemoveFailedInstallAsync(spaceId, integrationId);
            throw;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            await RemoveFailedInstallAsync(spaceId, integrationId);
            if (e is ClientException or ToolInputException)
            {
                throw new InvalidRequestException(e.Message);
            }

            logger.LogError(e, "The install of an MCP server failed.");
            throw new InvalidRequestException("The server did not start.");
        }

        return FormatResult(created.Name, attached: false, needsAuth, created.Id, tools, created.Transport, needsAuth ? false : await UsesComputerAsync(botId, ct));
    }

    private async Task<string> InstallLibraryAsync(Guid spaceId, Guid botId, string name, CancellationToken ct)
    {
        var integration = await db.Integrations.AsNoTracking()
            .Where(i => i.SpaceId == spaceId && EF.Functions.ILike(i.Name, LikePattern.Escape(name)))
            .FirstOrDefaultAsync(ct)
            ?? throw new InvalidRequestException($"The space has no integration with the name {name}.");
        await AttachAsync(spaceId, botId, integration.Id, ct);
        return FormatResult(integration.Name, attached: true, needsAuth: false, integration.Id.ToString(), [], integration.Transport, false);
    }

    private async Task RemoveFailedInstallAsync(Guid spaceId, Guid integrationId)
    {
        try
        {
            await DeleteAsync(spaceId, integrationId, CancellationToken.None);
        }
        catch (ClientException)
        {
            // The row is gone already. The connection close below still runs.
        }

        await connections.CloseAsync(integrationId);
    }

    private async Task<bool> UsesComputerAsync(Guid botId, CancellationToken ct) =>
        await db.Bots.AsNoTracking().Where(b => b.Id == botId).Select(b => b.UsesComputer).FirstOrDefaultAsync(ct);

    private void ValidateHttpsUrl(string url)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || url.Length > MaxValue
            || (uri.Scheme == "http" && !web.AllowPrivateNetworks))
        {
            throw new InvalidRequestException("The address must start with https://.");
        }
    }

    private static string ResolveSecret(string secretName, Dictionary<string, string> values, Guid botId)
    {
        if (!SecretName().IsMatch(secretName))
        {
            throw new InvalidRequestException("Give the name of a secret, not its value.");
        }

        if (!values.TryGetValue(secretName, out var value))
        {
            throw new InvalidRequestException($"The bot has no secret with this name. Ask the person to add it in the settings of the bot: /bots/{botId}. Do not ask for the value in the chat.");
        }

        return value;
    }

    private static string? Text(JToken? token)
    {
        var text = token is JValue { Type: JTokenType.String } value ? value.Value?.ToString()?.Trim() : null;
        return string.IsNullOrEmpty(text) ? null : text;
    }

    private static Dictionary<string, string> ObjectPairs(JToken? token, string label)
    {
        if (token is null || token.Type == JTokenType.Null)
        {
            return [];
        }

        if (token is not JObject obj)
        {
            throw new InvalidRequestException($"The {label} must be an object.");
        }

        var pairs = new Dictionary<string, string>();
        foreach (var property in obj.Properties())
        {
            if (property.Value.Type != JTokenType.String)
            {
                throw new InvalidRequestException($"The {label} must have text values.");
            }

            pairs[property.Name] = ((string)property.Value!).Trim();
        }

        return pairs;
    }

    private static List<string>? TextList(JToken? token)
    {
        if (token is null || token.Type == JTokenType.Null)
        {
            return null;
        }

        if (token is not JArray array)
        {
            throw new InvalidRequestException("The args must be a list of texts.");
        }

        var values = new List<string>();
        foreach (var item in array)
        {
            if (item is not JValue { Type: JTokenType.String } stringItem || stringItem.Value is not string text)
            {
                throw new InvalidRequestException("The args must be a list of texts.");
            }

            values.Add(text);
        }

        return values;
    }

    private static string FormatResult(string name, bool attached, bool needsAuth, string integrationId, IReadOnlyList<string> tools, string? transport, bool usesComputer)
    {
        if (attached)
        {
            return $"Attached: {name}.";
        }

        var text = new StringBuilder();
        text.AppendLine(needsAuth ? $"Installed: {name}. It needs a sign-in." : $"Installed: {name}.");
        if (needsAuth)
        {
            text.AppendLine($"Open /integrations/{integrationId} to allow the access.");
            return text.ToString().Trim();
        }

        if (tools.Count > 0)
        {
            text.AppendLine($"Tools: {string.Join(", ", tools.Take(30))}.");
        }

        text.AppendLine("The tools are ready now.");
        if (usesComputer && transport is IntegrationCatalog.Http or IntegrationCatalog.Computer)
        {
            text.AppendLine("The coding CLIs on the computer have the server.");
        }

        return text.ToString().Trim();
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
        catch (Exception e) when (!ct.IsCancellationRequested)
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
        await computers.SetupIfRunningAsync(botId, ct);
    }

    public async Task DetachAsync(Guid spaceId, Guid botId, Guid integrationId, CancellationToken ct)
    {
        await RequireBotAsync(spaceId, botId, ct);
        await db.BotIntegrations.Where(b => b.BotId == botId && b.IntegrationId == integrationId).ExecuteDeleteAsync(ct);
        await computers.SetupIfRunningAsync(botId, ct);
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
