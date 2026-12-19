using System.Security.Claims;
using Autobots.Agent.Push;
using Autobots.Auth;
using Autobots.Auth.Spaces;
using Autobots.Data;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Autobots.Serialization;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Api.Push;

public sealed record PushKeys(string? P256dh, string? Auth);

public sealed record SubscribeRequest(string? Endpoint, PushKeys? Keys);

public sealed record UnsubscribeRequest(string? Endpoint);

public sealed record NotificationSettingsDto(bool Replies, bool Approvals, bool Routines);

public static class PushExtensions
{
    private const int MaxEndpoint = 2000;

    /// <summary>
    /// Maps the Web Push routes: the public key, the subscription of this browser, and what the account wants a push for
    /// in a space.
    /// </summary>
    public static IEndpointRouteBuilder MapPush(this IEndpointRouteBuilder app)
    {
        var push = app.MapGroup("/api/push").RequireAuthorization().AddEndpointFilter(ClientErrors);

        push.MapGet("/key", async (PushSender sender, CancellationToken ct) => Reply.Ok(new { publicKey = await sender.PublicKeyAsync(ct) }));

        push.MapPost("/subscriptions", async (Body<SubscribeRequest> request, ClaimsPrincipal user, AutobotsDbContext db, CancellationToken ct) =>
        {
            var (endpoint, p256dh, auth) = Validate(request.Value);
            var accountId = AccountId(user);
            // One row for each browser. When another account signs in on the same browser, the row moves to that account.
            await db.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO push_subscriptions (id, account_id, endpoint, p256dh, auth, created_at)
                VALUES ({Ids.New()}, {accountId}, {endpoint}, {p256dh}, {auth}, {DateTimeOffset.UtcNow})
                ON CONFLICT (endpoint) DO UPDATE SET account_id = excluded.account_id, p256dh = excluded.p256dh, auth = excluded.auth
                """,
                ct);
            return Results.NoContent();
        });

        push.MapPost("/subscriptions/remove", async (Body<UnsubscribeRequest> request, ClaimsPrincipal user, AutobotsDbContext db, CancellationToken ct) =>
        {
            var accountId = AccountId(user);
            await db.PushSubscriptions.Where(s => s.AccountId == accountId && s.Endpoint == request.Value.Endpoint).ExecuteDeleteAsync(ct);
            return Results.NoContent();
        });

        var settings = app.MapGroup("/api/spaces/{id:guid}/notifications").RequireAuthorization(SpacePolicies.Member).AddEndpointFilter(ClientErrors);

        settings.MapGet("/", async (Guid id, ClaimsPrincipal user, AutobotsDbContext db, CancellationToken ct) =>
        {
            var accountId = AccountId(user);
            var row = await db.NotificationSettings.AsNoTracking().FirstOrDefaultAsync(s => s.AccountId == accountId && s.SpaceId == id, ct) ?? new NotificationSetting();
            return Reply.Ok(new NotificationSettingsDto(row.Replies, row.Approvals, row.Routines));
        });

        settings.MapPut("/", async (Guid id, Body<NotificationSettingsDto> request, ClaimsPrincipal user, AutobotsDbContext db, CancellationToken ct) =>
        {
            var accountId = AccountId(user);
            var value = request.Value;
            await db.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO notification_settings (account_id, space_id, replies, approvals, routines)
                VALUES ({accountId}, {id}, {value.Replies}, {value.Approvals}, {value.Routines})
                ON CONFLICT (account_id, space_id) DO UPDATE SET replies = excluded.replies, approvals = excluded.approvals, routines = excluded.routines
                """,
                ct);
            return Reply.Ok(value);
        });
        return app;
    }

    /// <summary>
    /// Checks a subscription. The server posts to the endpoint later, so it must be an https address; the push client
    /// also refuses private addresses.
    /// </summary>
    private static (string Endpoint, string P256dh, string Auth) Validate(SubscribeRequest request)
    {
        if (request.Endpoint is not { Length: > 0 and <= MaxEndpoint } endpoint
            || !Uri.TryCreate(endpoint, UriKind.Absolute, out var url)
            || url.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidRequestException("The endpoint must be an https address.");
        }

        if (KeyLength(request.Keys?.P256dh) != 65 || KeyLength(request.Keys?.Auth) != 16)
        {
            throw new InvalidRequestException("The subscription keys are not valid.");
        }

        return (endpoint, request.Keys!.P256dh!, request.Keys.Auth!);
    }

    private static int KeyLength(string? base64Url)
    {
        if (base64Url is not { Length: > 0 and <= 200 })
        {
            return -1;
        }

        var text = base64Url.Replace('-', '+').Replace('_', '/');
        text = text.PadRight(text.Length + ((4 - (text.Length % 4)) % 4), '=');
        var bytes = new byte[text.Length];
        return Convert.TryFromBase64String(text, bytes, out var written) ? written : -1;
    }

    private static Guid AccountId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static async ValueTask<object?> ClientErrors(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        catch (ClientException e)
        {
            return Reply.Json(new { error = e.Message }, e.StatusCode);
        }
    }
}
