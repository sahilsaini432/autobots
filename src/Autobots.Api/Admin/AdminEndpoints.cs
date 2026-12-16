using System.Security.Claims;
using Autobots.Auth;
using Autobots.Auth.Admin;
using Autobots.Data.Persistence;
using Autobots.Serialization;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Api.Admin;

public sealed record AdminAccountDto(string Id, string? Email, string Name, bool IsAdmin, int Spaces, DateTimeOffset CreatedAt);

public sealed record AdminSpaceDto(string Id, string Name, string? Owner, int Members, int Bots, DateTimeOffset CreatedAt);

/// <param name="LeaseOwner">The process that holds the run now, or null.</param>
public sealed record AdminRunDto(string Id, string Status, string Trigger, string? Bot, string? Space, string? Account, string? LeaseOwner, DateTimeOffset? LeaseExpiresAt, string? Error, DateTimeOffset CreatedAt);

public sealed record AdminComputerDto(string Id, string Kind, string Scope, string State, string? Space, string? Bot, DateTimeOffset? LastUsedAt, DateTimeOffset CreatedAt);

public sealed record AdminExperimentDto(string Key, IReadOnlyList<string> Variants, bool Enabled);

public sealed record SetAdminRequest(bool IsAdmin);

public sealed record SetEnabledRequest(bool Enabled);

public static class AdminExtensions
{
    /// <summary>The most rows that a list returns. The newest rows come first.</summary>
    private const int MaxRows = 200;

    /// <summary>Maps the routes of the admin area. Only an admin of the install can call them.</summary>
    public static IEndpointRouteBuilder MapAdmin(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/api/admin").RequireAuthorization(AdminPolicies.Install).AddEndpointFilter(ClientErrors);

        admin.MapGet("/accounts", async (string? q, AutobotsDbContext db, CancellationToken ct) =>
        {
            var accounts = db.Users.AsNoTracking();
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pattern = $"%{LikePattern.Escape(q.Trim())}%";
                accounts = accounts.Where(a => EF.Functions.ILike(a.Email!, pattern) || EF.Functions.ILike(a.Name, pattern));
            }

            var rows = await accounts
                .OrderByDescending(a => a.CreatedAt)
                .Take(MaxRows)
                .Select(a => new AdminAccountDto(a.Id.ToString(), a.Email, a.Name, a.IsAdmin, db.SpaceMembers.Count(m => m.AccountId == a.Id), a.CreatedAt))
                .ToListAsync(ct);
            return Reply.Ok(rows);
        });

        admin.MapPut("/accounts/{accountId:guid}/admin", async (Guid accountId, Body<SetAdminRequest> request, ClaimsPrincipal user, AutobotsDbContext db, CancellationToken ct) =>
        {
            // An admin cannot remove their own right, so the install always keeps an admin.
            if (!request.Value.IsAdmin && accountId == AccountId(user))
            {
                throw new InvalidRequestException("You cannot remove your own admin right.");
            }

            var changed = await db.Users.Where(a => a.Id == accountId).ExecuteUpdateAsync(s => s.SetProperty(a => a.IsAdmin, request.Value.IsAdmin), ct);
            return changed == 0 ? throw new NotFoundException("The account was not found.") : Results.NoContent();
        });

        admin.MapGet("/spaces", async (string? q, AutobotsDbContext db, CancellationToken ct) =>
        {
            var spaces = db.Spaces.AsNoTracking();
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pattern = $"%{LikePattern.Escape(q.Trim())}%";
                spaces = spaces.Where(s => EF.Functions.ILike(s.Name, pattern));
            }

            var rows = await spaces
                .OrderByDescending(s => s.CreatedAt)
                .Take(MaxRows)
                .Select(s => new AdminSpaceDto(
                    s.Id.ToString(),
                    s.Name,
                    db.SpaceMembers.Where(m => m.SpaceId == s.Id && m.Role == "owner").Select(m => db.Users.Where(a => a.Id == m.AccountId).Select(a => a.Email).FirstOrDefault()).FirstOrDefault(),
                    db.SpaceMembers.Count(m => m.SpaceId == s.Id),
                    db.Bots.Count(b => b.SpaceId == s.Id),
                    s.CreatedAt))
                .ToListAsync(ct);
            return Reply.Ok(rows);
        });

        admin.MapGet("/runs", async (string? status, AutobotsDbContext db, CancellationToken ct) =>
        {
            var runs = db.Runs.AsNoTracking();
            if (!string.IsNullOrWhiteSpace(status))
            {
                runs = runs.Where(r => r.Status == status);
            }

            var rows = await runs
                .OrderByDescending(r => r.CreatedAt)
                .Take(MaxRows)
                .Select(r => new AdminRunDto(
                    r.Id.ToString(),
                    r.Status,
                    r.Trigger,
                    db.Bots.Where(b => b.Id == r.BotId).Select(b => b.Name).FirstOrDefault(),
                    db.Spaces.Where(s => s.Id == r.SpaceId).Select(s => s.Name).FirstOrDefault(),
                    db.Users.Where(a => a.Id == r.AccountId).Select(a => a.Email).FirstOrDefault(),
                    r.LeaseOwner,
                    r.LeaseExpiresAt,
                    r.Error,
                    r.CreatedAt))
                .ToListAsync(ct);
            return Reply.Ok(rows);
        });

        admin.MapGet("/computers", async (AutobotsDbContext db, CancellationToken ct) =>
        {
            var rows = await db.Computers.AsNoTracking()
                .OrderByDescending(c => c.CreatedAt)
                .Take(MaxRows)
                .Select(c => new AdminComputerDto(
                    c.Id.ToString(),
                    c.Kind,
                    c.Scope,
                    c.State,
                    db.Spaces.Where(s => s.Id == c.SpaceId).Select(s => s.Name).FirstOrDefault(),
                    db.Bots.Where(b => b.ComputerId == c.Id).Select(b => b.Name).FirstOrDefault(),
                    c.LastUsedAt,
                    c.CreatedAt))
                .ToListAsync(ct);
            return Reply.Ok(rows);
        });

        admin.MapGet("/experiments", async (AutobotsDbContext db, CancellationToken ct) =>
        {
            var rows = await db.Experiments.AsNoTracking().OrderBy(x => x.Key).ToListAsync(ct);
            return Reply.Ok(rows.Select(x => new AdminExperimentDto(x.Key, x.Variants.Select(v => v.ToString()).ToList(), x.Enabled)).ToList());
        });

        admin.MapPut("/experiments/{key}", async (string key, Body<SetEnabledRequest> request, AutobotsDbContext db, CancellationToken ct) =>
        {
            var changed = await db.Experiments.Where(x => x.Key == key).ExecuteUpdateAsync(s => s.SetProperty(x => x.Enabled, request.Value.Enabled), ct);
            return changed == 0 ? throw new NotFoundException("The experiment was not found.") : Results.NoContent();
        });
        return app;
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
