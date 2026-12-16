using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Autobots.Api.Chats;
using Autobots.Auth;
using Autobots.Auth.ApiKeys;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Autobots.Serialization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Api.Devices;

public sealed record DeviceStartDto(string DeviceCode, string UserCode, string VerificationPath, int ExpiresIn);

public sealed record DeviceTokenRequest(string? DeviceCode);

public sealed record DeviceDecisionRequest(string? UserCode, bool Allow);

public static class DeviceLoginExtensions
{
    /// <summary>The page of the web app where the person enters the code.</summary>
    public const string VerificationPath = "/device";

    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    /// <summary>How long one token request waits for a decision. The CLI asks again after it.</summary>
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(50);

    /// <summary>Letters that a person cannot mix up, without vowels, so a code does not spell a word.</summary>
    private const string Alphabet = "BCDFGHJKLMNPQRSTVWXZ";

    private const string Purpose = "Autobots.DeviceLogin.v1";

    /// <summary>
    /// Maps the device code sign-in of the CLI. <c>start</c> and <c>token</c> need no sign-in; <c>decide</c> is for the
    /// signed-in person who enters the user code.
    /// </summary>
    public static IEndpointRouteBuilder MapDeviceLogin(this IEndpointRouteBuilder app)
    {
        var device = app.MapGroup("/api/auth/device").AddEndpointFilter(ClientErrors);

        device.MapPost("/start", async (AutobotsDbContext db, CancellationToken ct) =>
        {
            await db.DeviceLogins.Where(d => d.ExpiresAt < DateTimeOffset.UtcNow).ExecuteDeleteAsync(ct);
            var deviceCode = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
            var userCode = new string(RandomNumberGenerator.GetItems(Alphabet.AsSpan(), 8));
            db.DeviceLogins.Add(new DeviceLogin { DeviceCodeHash = Hash(deviceCode), UserCode = userCode, ExpiresAt = DateTimeOffset.UtcNow + Lifetime });
            await db.SaveChangesAsync(ct);
            return Reply.Ok(new DeviceStartDto(deviceCode, $"{userCode[..4]}-{userCode[4..]}", VerificationPath, (int)Lifetime.TotalSeconds));
        });

        device.MapPost("/token", async (Body<DeviceTokenRequest> request, AutobotsDbContext db, SignalListener signals, IDataProtectionProvider protection, CancellationToken ct) =>
        {
            var hash = Hash(request.Value.DeviceCode ?? "");
            var id = await db.DeviceLogins.Where(d => d.DeviceCodeHash == hash).Select(d => (Guid?)d.Id).FirstOrDefaultAsync(ct)
                ?? throw new NotFoundException("This code is not known. Start the sign-in again.");

            // The wait starts before the read, so a decision between the two is not lost.
            var next = signals.NextAsync(Topic(id), Wait, ct);
            var row = await db.DeviceLogins.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);
            if (row is { State: "pending" } && row.ExpiresAt > DateTimeOffset.UtcNow)
            {
                await next;
                row = await db.DeviceLogins.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);
            }

            if (row is null || row.ExpiresAt <= DateTimeOffset.UtcNow)
            {
                throw new NotFoundException("The code expired. Start the sign-in again.");
            }

            switch (row.State)
            {
                case "pending":
                    return Reply.Json(new { status = "pending" }, StatusCodes.Status202Accepted);
                case "denied":
                    await db.DeviceLogins.Where(d => d.Id == id).ExecuteDeleteAsync(ct);
                    throw new ForbiddenException("The sign-in was denied.");
            }

            // The key goes out once: the row that holds it is deleted in the same statement that reads it.
            var taken = await db.Database
                .SqlQuery<string>($"DELETE FROM device_logins WHERE id = {id} AND state = 'allowed' RETURNING protected_key AS \"Value\"")
                .ToListAsync(ct);
            return taken is [{ } key]
                ? Reply.Ok(new { apiKey = protection.CreateProtector(Purpose).Unprotect(key) })
                : throw new NotFoundException("The key was already taken. Start the sign-in again.");
        });

        device.MapPost("/decide", async (Body<DeviceDecisionRequest> request, ClaimsPrincipal user, AutobotsDbContext db, ApiKeyService keys, IDataProtectionProvider protection, CancellationToken ct) =>
        {
            var code = new string((request.Value.UserCode ?? "").Where(char.IsAsciiLetter).Select(char.ToUpperInvariant).ToArray());
            var row = await db.DeviceLogins.FirstOrDefaultAsync(d => d.UserCode == code && d.State == "pending" && d.ExpiresAt > DateTimeOffset.UtcNow, ct)
                ?? throw new NotFoundException("This code is not valid or it expired.");
            var accountId = Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
            row.AccountId = accountId;
            if (request.Value.Allow)
            {
                var key = await keys.CreateAsync(accountId, "CLI", ct);
                row.ProtectedKey = protection.CreateProtector(Purpose).Protect(key.Secret);
                row.State = "allowed";
            }
            else
            {
                row.State = "denied";
            }

            await db.SaveChangesAsync(ct);
            await new PostgresSignalPublisher(db).PublishAsync(Topic(row.Id), ct);
            return Results.NoContent();
        }).RequireAuthorization();
        return app;
    }

    private static string Topic(Guid id) => $"device:{id:D}";

    private static string Hash(string deviceCode) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(deviceCode)));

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
