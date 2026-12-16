using System.Net;
using System.Security.Cryptography;
using Autobots.Agent.Tools;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Lib.Net.Http.WebPush;
using Lib.Net.Http.WebPush.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using WebPushSubscription = Lib.Net.Http.WebPush.PushSubscription;

namespace Autobots.Agent.Push;

/// <summary>What a push is about. Each kind has its own switch in the notification settings of a space.</summary>
public enum PushKind
{
    Reply,
    Approval,
    Routine,
}

/// <summary>The content of a push. The service worker shows the title and the body, and opens the path on a tap.</summary>
public sealed record PushNote(string Title, string Body, string Path, string Tag);

public sealed class PushOptions
{
    /// <summary>The contact that push services see in the VAPID token: a <c>mailto:</c> or <c>https:</c> address.</summary>
    public string Subject { get; set; } = "mailto:admin@example.com";

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);
}

/// <summary>
/// Sends Web Push messages to the browsers of an account. A push is best effort: a failure is logged, and a push service
/// that says the subscription is gone (404 or 410) makes the sender delete it.
/// </summary>
public sealed partial class PushSender : IDisposable
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IDataProtector _protector;
    private readonly PushOptions _options;
    private readonly ILogger<PushSender> _logger;
    private readonly HttpClient _http;
    private readonly PushServiceClient _client;
    private readonly SemaphoreSlim _keyLock = new(1, 1);
    private VapidAuthentication? _vapid;
    private string? _publicKey;

    public PushSender(IServiceScopeFactory scopes, IDataProtectionProvider protection, PushOptions options, WebToolOptions web, ILogger<PushSender> logger)
    {
        _scopes = scopes;
        _protector = protection.CreateProtector("Autobots.Push.v1");
        _options = options;
        _logger = logger;
        // The endpoint comes from a client, so the push client reaches only public addresses, as web_fetch does.
        _http = WebFetchTool.CreatePublicClient(new WebToolOptions { AllowPrivateNetworks = web.AllowPrivateNetworks, Timeout = options.Timeout }, "Autobots/1.0 (+push)");
        _client = new PushServiceClient(_http) { AutoRetryAfter = false };
    }

    /// <summary>The public VAPID key, base64url. A browser needs it to subscribe.</summary>
    public async Task<string> PublicKeyAsync(CancellationToken cancellationToken)
    {
        await KeysAsync(cancellationToken);
        return _publicKey!;
    }

    /// <summary>Sends the note to each browser of the account, when the settings of the space allow this kind.</summary>
    public async Task SendAsync(Guid accountId, Guid spaceId, PushKind kind, PushNote note, CancellationToken cancellationToken)
    {
        List<Data.Entities.PushSubscription> subscriptions;
        using (var scope = _scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
            var setting = await db.NotificationSettings.AsNoTracking().FirstOrDefaultAsync(s => s.AccountId == accountId && s.SpaceId == spaceId, cancellationToken);
            if (setting is not null && !(kind switch { PushKind.Reply => setting.Replies, PushKind.Approval => setting.Approvals, _ => setting.Routines }))
            {
                return;
            }

            subscriptions = await db.PushSubscriptions.AsNoTracking().Where(s => s.AccountId == accountId).ToListAsync(cancellationToken);
        }

        if (subscriptions.Count == 0)
        {
            return;
        }

        var vapid = await KeysAsync(cancellationToken);
        var payload = JsonConvert.SerializeObject(new { title = note.Title, body = note.Body, url = note.Path, tag = note.Tag });
        foreach (var row in subscriptions)
        {
            var target = new WebPushSubscription { Endpoint = row.Endpoint };
            target.SetKey(PushEncryptionKeyName.P256DH, row.P256dh);
            target.SetKey(PushEncryptionKeyName.Auth, row.Auth);
            try
            {
                await _client.RequestPushMessageDeliveryAsync(target, new PushMessage(payload) { Topic = TopicOf(note.Tag), TimeToLive = 86400 }, vapid, VapidAuthenticationScheme.Vapid, cancellationToken);
            }
            catch (PushServiceClientException e) when (e.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                await ForgetAsync(row.Id);
            }
            catch (Exception e) when (e is HttpRequestException or PushServiceClientException or ArgumentException or FormatException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                LogPushFailed(_logger, accountId, e);
            }
        }
    }

    public void Dispose()
    {
        _http.Dispose();
        _vapid?.Dispose();
        _keyLock.Dispose();
    }

    /// <summary>The key pair of this installation. The first process that needs it makes it; a second one keeps the first row.</summary>
    private async Task<VapidAuthentication> KeysAsync(CancellationToken cancellationToken)
    {
        if (_vapid is { } ready)
        {
            return ready;
        }

        await _keyLock.WaitAsync(cancellationToken);
        try
        {
            if (_vapid is { } again)
            {
                return again;
            }

            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
            var row = await db.VapidKeys.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
            if (row is null)
            {
                using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                var parameters = key.ExportParameters(includePrivateParameters: true);
                var publicKey = Base64Url([0x04, .. parameters.Q.X!, .. parameters.Q.Y!]);
                var privateKey = _protector.Protect(Base64Url(parameters.D!));
                await db.Database.ExecuteSqlAsync(
                    $"INSERT INTO vapid_keys (id, public_key, protected_private_key, created_at) VALUES (1, {publicKey}, {privateKey}, {DateTimeOffset.UtcNow}) ON CONFLICT (id) DO NOTHING",
                    cancellationToken);
                row = await db.VapidKeys.AsNoTracking().FirstAsync(cancellationToken);
            }

            _publicKey = row.PublicKey;
            _vapid = new VapidAuthentication(row.PublicKey, _protector.Unprotect(row.ProtectedPrivateKey)) { Subject = _options.Subject };
            return _vapid;
        }
        finally
        {
            _keyLock.Release();
        }
    }

    private async Task ForgetAsync(Guid subscriptionId)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        await db.PushSubscriptions.Where(s => s.Id == subscriptionId).ExecuteDeleteAsync();
    }

    /// <summary>A push service keeps only the newest message of a topic, so a new reply replaces an old one of the chat.</summary>
    private static string TopicOf(string tag) => new(tag.Where(char.IsAsciiLetterOrDigit).Take(32).ToArray());

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    [LoggerMessage(Level = LogLevel.Warning, Message = "A push to account {AccountId} failed.")]
    private static partial void LogPushFailed(ILogger logger, Guid accountId, Exception e);
}
