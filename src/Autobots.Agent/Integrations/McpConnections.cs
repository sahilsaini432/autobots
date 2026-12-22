using Autobots.Auth;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Autobots.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Authentication;
using ModelContextProtocol.Client;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Autobots.Agent.Integrations;

/// <summary>An open connection to one MCP server and the tools that it listed.</summary>
public sealed record McpSession(McpClient Client, IReadOnlyList<McpClientTool> Tools);

/// <summary>The outcome of a test of an integration. <see cref="Status"/> is <c>ok</c>, <c>needs-auth</c> or <c>error</c>.</summary>
public sealed record McpTestResult(string Status, Uri? AuthorizationUrl = null, IReadOnlyList<string>? Tools = null, string? Error = null);

/// <summary>The server needs a person to allow the access first. The text goes to the model or to the person.</summary>
public sealed class McpAuthRequiredException() : Exception("This integration needs a person to allow the access. Open the integrations page and test it.");

/// <summary>
/// Opens and keeps the connections to MCP servers. A connection stays open after a use and closes when nobody used it for
/// <see cref="McpOptions.IdleTimeout"/>, or when the integration changes. A stdio server is a child process of this process.
/// </summary>
public sealed partial class McpConnections(
    IServiceScopeFactory scopes,
    SecretProtector protector,
    McpOptions options,
    ILoggerFactory loggers) : IAsyncDisposable
{
    private sealed class Entry(string stamp, Task<McpSession> session)
    {
        public string Stamp { get; } = stamp;
        public Task<McpSession> Session { get; } = session;
        public DateTimeOffset LastUsed { get; set; } = DateTimeOffset.UtcNow;
    }

    private readonly Dictionary<Guid, Entry> _entries = [];
    private readonly Dictionary<Guid, TaskCompletionSource<string>> _pending = [];
    private readonly Dictionary<Guid, SemaphoreSlim> _refreshGates = [];
    private readonly Dictionary<Guid, DateTimeOffset> _refreshFailedUntil = [];
    private readonly ILogger _logger = loggers.CreateLogger<McpConnections>();

    /// <summary>Returns the open connection of an integration. It opens one when there is none. The run does not wait for a person.</summary>
    public async Task<McpSession> GetAsync(Guid integrationId, CancellationToken cancellationToken)
    {
        var (integration, config) = await LoadAsync(integrationId, cancellationToken);
        var stamp = StampOf(integration, config);
        Entry entry;
        List<Entry> expired;
        lock (_entries)
        {
            expired = TakeExpired();
            if (_entries.TryGetValue(integrationId, out var existing) && existing.Stamp == stamp && !existing.Session.IsFaulted)
            {
                entry = existing;
            }
            else
            {
                if (existing is not null)
                {
                    expired.Add(existing);
                }

                entry = new Entry(stamp, ConnectAsync(integration, config, null, TimeSpan.Zero, CancellationToken.None));
                _entries[integrationId] = entry;
            }

            entry.LastUsed = DateTimeOffset.UtcNow;
        }

        CloseInBackground(expired);
        try
        {
            return await entry.Session.WaitAsync(cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            lock (_entries)
            {
                if (_entries.TryGetValue(integrationId, out var current) && current == entry)
                {
                    _entries.Remove(integrationId);
                }
            }

            throw;
        }
    }

    /// <summary>
    /// Refreshes the OAuth token of an <c>http</c> integration when it ends in less than 60 seconds and it has a refresh token.
    /// A short separate connection does the refresh and then closes. The open connections stay untouched.
    /// A failure goes to the log and is not tried again for 5 minutes.
    /// </summary>
    public async Task RefreshTokenAsync(Guid integrationId, CancellationToken cancellationToken)
    {
        SemaphoreSlim gate;
        lock (_refreshGates)
        {
            if (_refreshFailedUntil.TryGetValue(integrationId, out var retryAt) && retryAt > DateTimeOffset.UtcNow)
            {
                return;
            }

            gate = _refreshGates.GetValueOrDefault(integrationId) ?? new SemaphoreSlim(1, 1);
            _refreshGates[integrationId] = gate;
        }

        try
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                var (integration, config) = await LoadAsync(integrationId, cancellationToken);
                if (integration.Transport != IntegrationCatalog.Http)
                {
                    return;
                }

                var token = config.OAuth?.Token?.ToObject<TokenContainer>();
                if (token is null || string.IsNullOrEmpty(token.RefreshToken) || token.ExpiresIn is not { } expiresIn)
                {
                    return;
                }

                if (token.ObtainedAt + TimeSpan.FromSeconds(expiresIn) - DateTimeOffset.UtcNow >= TimeSpan.FromSeconds(60))
                {
                    return;
                }

                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                limit.CancelAfter(TimeSpan.FromSeconds(15));
                var session = await ConnectAsync(integration, config, null, TimeSpan.Zero, limit.Token);
                await session.Client.DisposeAsync();
            }
            finally
            {
                gate.Release();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            lock (_refreshGates)
            {
                _refreshFailedUntil[integrationId] = DateTimeOffset.UtcNow.AddMinutes(5);
            }

            LogRefreshFailed(_logger, integrationId, e);
        }
    }

    /// <summary>
    /// Connects to a server and lists its tools. If the server asks for OAuth, this returns the address where the person
    /// allows the access. The connection then waits for <see cref="CompleteOAuth"/>, and it is kept when it is ready.
    /// </summary>
    public async Task<McpTestResult> TestAsync(Guid integrationId, CancellationToken cancellationToken)
    {
        await CloseAsync(integrationId);
        var (integration, config) = await LoadAsync(integrationId, cancellationToken);
        var code = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var authorization = new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_pending)
        {
            _pending[integrationId] = code;
        }

        var connecting = Task.Run(() => ConnectAsync(
            integration,
            config,
            async (uri, _, token) =>
            {
                authorization.TrySetResult(uri);
                return await code.Task.WaitAsync(options.OAuthTimeout, token);
            },
            options.OAuthTimeout,
            CancellationToken.None), CancellationToken.None);

        var first = await Task.WhenAny(connecting, authorization.Task).WaitAsync(cancellationToken);
        if (first == authorization.Task)
        {
            // The connection continues after the person allowed the access. Then it is kept for the runs.
            _ = KeepWhenReadyAsync(integrationId, StampOf(integration, config), connecting, code);
            return new McpTestResult("needs-auth", await authorization.Task);
        }

        lock (_pending)
        {
            _pending.Remove(integrationId);
        }

        try
        {
            var session = await connecting;
            Keep(integrationId, StampOf(integration, config), connecting);
            return new McpTestResult("ok", Tools: [.. session.Tools.Select(t => t.Name)]);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogConnectFailed(_logger, integrationId, e);
            return new McpTestResult("error", Error: Describe(e));
        }
    }

    /// <summary>Gives the code of the OAuth server to the connection that waits for it.</summary>
    public void CompleteOAuth(Guid integrationId, string code)
    {
        TaskCompletionSource<string>? waiting;
        lock (_pending)
        {
            _pending.Remove(integrationId, out waiting);
        }

        if (waiting is null || !waiting.TrySetResult(code))
        {
            throw new InvalidRequestException("This access request has ended. Test the integration again.");
        }
    }

    /// <summary>Closes the connection of an integration, for example after the integration changed or was removed.</summary>
    public async Task CloseAsync(Guid integrationId)
    {
        Entry? entry;
        lock (_entries)
        {
            _entries.Remove(integrationId, out entry);
        }

        lock (_pending)
        {
            if (_pending.Remove(integrationId, out var waiting))
            {
                waiting.TrySetCanceled();
            }
        }

        if (entry is not null)
        {
            await DisposeAsync(entry);
        }
    }

    public async ValueTask DisposeAsync()
    {
        List<Entry> all;
        lock (_entries)
        {
            all = [.. _entries.Values];
            _entries.Clear();
        }

        foreach (var entry in all)
        {
            await DisposeAsync(entry);
        }
    }

    private async Task KeepWhenReadyAsync(Guid integrationId, string stamp, Task<McpSession> connecting, TaskCompletionSource<string> code)
    {
        try
        {
            await connecting;
            Keep(integrationId, stamp, connecting);
        }
        catch (Exception e)
        {
            LogConnectFailed(_logger, integrationId, e);
        }
        finally
        {
            lock (_pending)
            {
                if (_pending.TryGetValue(integrationId, out var current) && current == code)
                {
                    _pending.Remove(integrationId);
                }
            }
        }
    }

    private void Keep(Guid integrationId, string stamp, Task<McpSession> session)
    {
        Entry? old;
        lock (_entries)
        {
            _entries.Remove(integrationId, out old);
            _entries[integrationId] = new Entry(stamp, session);
        }

        if (old is not null)
        {
            CloseInBackground([old]);
        }
    }

    private List<Entry> TakeExpired()
    {
        var limit = DateTimeOffset.UtcNow - options.IdleTimeout;
        var expired = _entries.Where(e => e.Value.LastUsed < limit).ToList();
        foreach (var (id, _) in expired)
        {
            _entries.Remove(id);
        }

        return [.. expired.Select(e => e.Value)];
    }

    private static void CloseInBackground(List<Entry> entries)
    {
        foreach (var entry in entries)
        {
            _ = DisposeAsync(entry);
        }
    }

    private static async Task DisposeAsync(Entry entry)
    {
        try
        {
            if (entry.Session.IsCompletedSuccessfully)
            {
                await entry.Session.Result.Client.DisposeAsync();
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // The server is gone already. There is nothing left to close.
        }
    }

    private async Task<(Integration Integration, McpServerConfig Config)> LoadAsync(Guid integrationId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var integration = await db.Integrations.AsNoTracking().FirstOrDefaultAsync(i => i.Id == integrationId, cancellationToken)
            ?? throw new NotFoundException("This integration does not exist.");
        return (integration, McpServerConfig.Read(integration, protector));
    }

    /// <summary>Text that changes when the server must be opened again. The OAuth tokens are not in it, because a refresh changes them.</summary>
    private static string StampOf(Integration integration, McpServerConfig config) =>
        JsonConvert.SerializeObject(new { integration.Transport, integration.Url, config.Command, config.Args, config.Env, config.Headers });

    private async Task<McpSession> ConnectAsync(
        Integration integration, McpServerConfig config, AuthorizationRedirectDelegate? authorize, TimeSpan authorizationTime, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(options.ConnectTimeout + authorizationTime);
        IClientTransport transport = integration.Transport switch
        {
            IntegrationCatalog.Stdio => StdioTransport(integration, config),
            IntegrationCatalog.Http => HttpTransport(integration, config, authorize),
            _ => throw new InvalidRequestException("The transport must be http or stdio."),
        };

        var client = await McpClient.CreateAsync(transport, new McpClientOptions { ClientInfo = new() { Name = "Autobots", Version = "1.0" } }, loggers, limit.Token);
        try
        {
            var tools = await client.ListToolsAsync(cancellationToken: limit.Token);
            return new McpSession(client, [.. tools]);
        }
        catch
        {
            await client.DisposeAsync();
            throw;
        }
    }

    private StdioClientTransport StdioTransport(Integration integration, McpServerConfig config)
    {
        if (!options.AllowStdio)
        {
            throw new InvalidRequestException("This server does not run local MCP programs.");
        }

        // The program gets only the variables that its integration sets, so it cannot read the secrets of this process.
        var environment = StdioClientTransportOptions.GetDefaultEnvironmentVariables()
            .ToDictionary(p => p.Key, p => (string?)p.Value);
        foreach (var (name, value) in config.Env)
        {
            environment[name] = value;
        }

        return new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = integration.Name,
            Command = config.Command ?? throw new InvalidRequestException("A stdio integration needs a command."),
            Arguments = config.Args,
            InheritEnvironmentVariables = false,
            EnvironmentVariables = environment,
        }, loggers);
    }

    private HttpClientTransport HttpTransport(Integration integration, McpServerConfig config, AuthorizationRedirectDelegate? authorize)
    {
        var transport = new HttpClientTransportOptions
        {
            Name = integration.Name,
            Endpoint = new Uri(integration.Url ?? throw new InvalidRequestException("An http integration needs an address.")),
            TransportMode = HttpTransportMode.AutoDetect,
            AdditionalHeaders = config.Headers,
        };
        if (options.OAuthRedirectBase is { Length: > 0 } redirect)
        {
            transport.OAuth = new ClientOAuthOptions
            {
                RedirectUri = new Uri($"{redirect.TrimEnd('/')}/integrations/{integration.Id:D}/oauth/callback"),
                ClientId = config.OAuth?.ClientId,
                ClientSecret = config.OAuth?.ClientSecret,
                TokenCache = new IntegrationTokenCache(scopes, protector, integration.Id),
                DynamicClientRegistration = new DynamicClientRegistrationOptions
                {
                    ClientName = "Autobots",
                    ResponseDelegate = (response, token) => SaveClientAsync(integration.Id, response, token),
                },
                // A run cannot wait for a person, so without a page that waits, the flow ends at once.
                AuthorizationRedirectDelegate = authorize ?? ((_, _, _) => throw new McpAuthRequiredException()),
            };
        }

        return new HttpClientTransport(transport, loggers);
    }

    private async Task SaveClientAsync(Guid integrationId, DynamicClientRegistrationResponse response, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var row = await db.Integrations.FirstAsync(i => i.Id == integrationId, cancellationToken);
        var config = McpServerConfig.Read(row, protector);
        config.OAuth ??= new McpOAuthState();
        config.OAuth.ClientId = response.ClientId;
        config.OAuth.ClientSecret = response.ClientSecret;
        config.Write(row, protector);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>A short text for a person. It has no stack trace and no secret.</summary>
    public static string Describe(Exception e) => e switch
    {
        McpAuthRequiredException => e.Message,
        ClientException => e.Message,
        TimeoutException or OperationCanceledException => "The server did not answer in time.",
        _ => e.InnerException is { } inner && inner.Message.Length < 200 ? $"{e.Message} {inner.Message}" : e.Message,
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cannot connect to the MCP server of integration {IntegrationId}.")]
    private static partial void LogConnectFailed(ILogger logger, Guid integrationId, Exception e);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cannot refresh the token of integration {IntegrationId}.")]
    private static partial void LogRefreshFailed(ILogger logger, Guid integrationId, Exception e);
}

/// <summary>Keeps the OAuth tokens of an integration in its encrypted config, so they stay after a restart.</summary>
internal sealed class IntegrationTokenCache(IServiceScopeFactory scopes, SecretProtector protector, Guid integrationId) : ITokenCache
{
    public async ValueTask<TokenContainer?> GetTokensAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var row = await db.Integrations.AsNoTracking().FirstOrDefaultAsync(i => i.Id == integrationId, cancellationToken);
        return row is null ? null : McpServerConfig.Read(row, protector).OAuth?.Token?.ToObject<TokenContainer>();
    }

    public async ValueTask StoreTokensAsync(TokenContainer tokens, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var row = await db.Integrations.FirstOrDefaultAsync(i => i.Id == integrationId, cancellationToken);
        if (row is null)
        {
            return;
        }

        var config = McpServerConfig.Read(row, protector);
        config.OAuth ??= new McpOAuthState();
        config.OAuth.Token = JObject.FromObject(tokens);
        config.Write(row, protector);
        await db.SaveChangesAsync(cancellationToken);
    }
}
