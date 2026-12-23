#pragma warning disable ExperimentalTeamsSocketMode // Socket mode is experimental in Microsoft.Teams.Apps; the package may change its API in a future release.
using System.Net;
using System.Text.Json;
using Autobots.Auth;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Teams.Apps;
using Microsoft.Teams.Apps.SocketMode;

namespace Autobots.Messaging.Teams;

/// <summary>
/// The Microsoft Teams provider. Each bot has its own Teams bot, and the connection runs outbound
/// over socket mode, so the server needs no public address. The package refuses socket mode in a
/// host with a web server, so each connection runs in a small host of its own.
/// </summary>
public sealed partial class TeamsProvider(IHttpClientFactory httpFactory, ILogger<TeamsProvider> logger) : IMessagingProvider
{
    public const string HttpClientName = "teams";
    public const int MessageLimit = 20000;

    private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);

    public string Id => MessagingCatalog.Teams;

    public async Task<string> VerifyAsync(string credential, CancellationToken cancellationToken)
    {
        var values = ParseCredential(credential);
        using var tokenTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        tokenTimeout.CancelAfter(OpenTimeout);
        try
        {
            await RequestTokenAsync(values, tokenTimeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidRequestException("Microsoft did not answer. Try again.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(OpenTimeout);
        IHost? host = null;
        try
        {
            (host, var app) = CreateHost(values);
            app.OnMessage((_, _) => Task.CompletedTask);
            await host.StartAsync(timeout.Token);
            await WaitReadyAsync(app, timeout.Token);
            return "Teams bot";
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            if (host is not null)
            {
                await DisposeHostAsync(host);
            }

            throw new InvalidRequestException("Teams did not open the connection. Make sure that the bot uses socket mode.");
        }
        catch
        {
            if (host is not null)
            {
                await DisposeHostAsync(host);
            }

            throw;
        }
    }

    public async Task<IMessagingSession> OpenAsync(string credential, Func<InboundMessage, Task> onMessage, CancellationToken cancellationToken)
    {
        var values = ParseCredential(credential);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(OpenTimeout);
        IHost? host = null;
        try
        {
            await RequestTokenAsync(values, timeout.Token);
            (host, var app) = CreateHost(values);
            var session = new TeamsSession(host, app);
            var socketMode = app.SocketMode ?? throw new InvalidOperationException("The Teams socket mode is not set up.");
            socketMode.Events.Disconnected += (_, args) =>
            {
                if (args.Terminal)
                {
                    session.MarkLost();
                }
            };
            app.OnMessage(async (context, ct) =>
            {
                if (context.Activity is MessageActivity activity)
                {
                    await HandleAsync(activity, onMessage);
                }
            });
            await host.StartAsync(timeout.Token);
            await WaitReadyAsync(app, timeout.Token);
            return session;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            if (host is not null)
            {
                await DisposeHostAsync(host);
            }

            throw new TimeoutException("Teams did not open the connection in time.");
        }
        catch
        {
            if (host is not null)
            {
                await DisposeHostAsync(host);
            }

            throw;
        }
    }

    /// <summary>
    /// Checks a reply address before a send. Teams takes only an absolute <c>https</c> service URL.
    /// </summary>
    public static Uri ParseServiceUrl(string? replyAddress)
    {
        if (!Uri.TryCreate(replyAddress, UriKind.Absolute, out var uri) || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The Teams reply address is not a valid HTTPS URL.");
        }

        return uri;
    }

    private async Task HandleAsync(MessageActivity activity, Func<InboundMessage, Task> onMessage)
    {
        try
        {
            if (TeamsMessages.ToInbound(activity) is { } inbound)
            {
                await onMessage(inbound);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            LogHandleFailed(logger, e);
        }
    }

    /// <summary>Asks Microsoft for a token first, so a bad secret fails at once instead of after the socket retry delay.</summary>
    private async Task RequestTokenAsync(TeamsCredential values, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://login.microsoftonline.com/{values.TenantId}/oauth2/v2.0/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = values.ClientId,
                ["client_secret"] = values.ClientSecret,
                ["scope"] = "https://api.botframework.com/.default",
            }),
        };
        HttpResponseMessage response;
        try
        {
            // The body of the answer holds a token. Do not read it or log it.
            response = await httpFactory.CreateClient(HttpClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (HttpRequestException)
        {
            throw new InvalidRequestException("Microsoft did not answer. Try again.");
        }

        using (response)
        {
            if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
            {
                throw new InvalidRequestException("Microsoft did not accept these values. Check the client ID, the client secret and the tenant ID.");
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidRequestException("Microsoft did not answer. Try again.");
            }
        }
    }

    private static (IHost Host, TeamsBotApplication App) CreateHost(TeamsCredential values)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AzureAd:Instance"] = "https://login.microsoftonline.com/",
            ["AzureAd:TenantId"] = values.TenantId,
            ["AzureAd:ClientId"] = values.ClientId,
            ["AzureAd:ClientCredentials:0:SourceType"] = "ClientSecret",
            ["AzureAd:ClientCredentials:0:ClientSecret"] = values.ClientSecret,
        });
        builder.Services.AddTeamsBotApplication(o => o.UseSocketMode());
        builder.Services.AddSingleton<IHostLifetime, NoLifetime>();
        var host = builder.Build();
        var app = host.UseTeamsBotApplication();
        return (host, app);
    }

    private static async Task WaitReadyAsync(TeamsBotApplication app, CancellationToken cancellationToken)
    {
        var socketMode = app.SocketMode ?? throw new InvalidOperationException("The Teams socket mode is not set up.");
        while (socketMode.Status != SocketModeStatus.Ready)
        {
            if (socketMode.Status == SocketModeStatus.Stopped)
            {
                throw new InvalidOperationException("The Teams socket stopped before it was ready.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
        }
    }

    private static async Task DisposeHostAsync(IHost host)
    {
        try
        {
            using var timeout = new CancellationTokenSource(StopTimeout);
            await host.StopAsync(timeout.Token);
        }
        catch (Exception)
        {
            // The host is going away either way.
        }

        try
        {
            host.Dispose();
        }
        catch (Exception)
        {
            // The host is going away either way.
        }
    }

    private static TeamsCredential ParseCredential(string credential)
    {
        string? clientId = null;
        string? clientSecret = null;
        string? tenantId = null;
        try
        {
            using var document = JsonDocument.Parse(credential);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                clientId = Text(document.RootElement, "clientId");
                clientSecret = Text(document.RootElement, "clientSecret");
                tenantId = Text(document.RootElement, "tenantId");
            }
        }
        catch (JsonException)
        {
            // The checks below report the missing values.
        }

        if (!Guid.TryParse(clientId, out _))
        {
            throw new InvalidRequestException("The client ID is not valid.");
        }

        if (!Guid.TryParse(tenantId, out _))
        {
            throw new InvalidRequestException("The tenant ID is not valid.");
        }

        if (string.IsNullOrWhiteSpace(clientSecret))
        {
            throw new InvalidRequestException("The client secret is not valid.");
        }

        return new TeamsCredential(clientId!, clientSecret, tenantId!);
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    [LoggerMessage(Level = LogLevel.Warning, Message = "A Teams message could not be handled.")]
    private static partial void LogHandleFailed(ILogger logger, Exception e);

    private sealed class TeamsSession(IHost host, TeamsBotApplication app) : IMessagingSession
    {
        private volatile bool _lost;

        public bool IsLost => _lost;

        public void MarkLost() => _lost = true;

        public async Task SendAsync(string conversationId, string? replyAddress, string text, CancellationToken cancellationToken)
        {
            var serviceUrl = ParseServiceUrl(replyAddress);
            foreach (var chunk in TextChunks.Split(text, MessageLimit))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await app.SendAsync(conversationId, new MessageActivityInput().WithText(chunk, TextFormat.Markdown), serviceUrl, null, cancellationToken);
            }
        }

        public async ValueTask DisposeAsync() => await DisposeHostAsync(host);
    }

    /// <summary>The small host must not react to Ctrl+C; the process that owns it stops it.</summary>
    private sealed class NoLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public static Task WaitForShutdownAsync(CancellationToken cancellationToken = default) =>
            Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed record TeamsCredential(string ClientId, string ClientSecret, string TenantId);
}
#pragma warning restore ExperimentalTeamsSocketMode
