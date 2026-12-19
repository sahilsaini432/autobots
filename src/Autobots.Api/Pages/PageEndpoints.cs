using System.Security.Claims;
using System.Security.Cryptography;
using Autobots.Agent.Pages;
using Autobots.Auth;
using Autobots.Auth.Spaces;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Autobots.Data.Storage;
using Autobots.Serialization;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Api.Pages;

public sealed record PageSummaryDto(string Id, string Title, int Version, string? BotId, string? ThreadId, bool Shared, DateTimeOffset UpdatedAt);

/// <param name="ShareToken">Set while the page is shared. Only the owner sees it.</param>
public sealed record PageDto(string Id, string Title, int Version, string Content, string? BotId, string? ThreadId, string? ShareToken, DateTimeOffset UpdatedAt);

public sealed record ShareRequest(bool Shared);

public static class PageExtensions
{
    /// <summary>
    /// Maps the page routes. A page belongs to the person of the chat that made it, under <c>/api/spaces/{id}/pages</c>.
    /// A shared page is readable without sign-in under <c>/api/public/pages/{token}</c>.
    /// </summary>
    public static IEndpointRouteBuilder MapPages(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/spaces/{id:guid}/pages")
            .RequireAuthorization(SpacePolicies.Member)
            .AddEndpointFilter(ClientErrors);

        group.MapGet("/", async (Guid id, ClaimsPrincipal user, AutobotsDbContext db, CancellationToken ct) =>
        {
            var accountId = AccountId(user);
            var pages = await db.Pages.Where(p => p.SpaceId == id && p.AccountId == accountId).OrderByDescending(p => p.UpdatedAt).ToListAsync(ct);
            return Reply.Ok(pages.Select(p => new PageSummaryDto(
                p.Id.ToString(), p.Title, p.CurrentVersion, p.BotId?.ToString(), p.ThreadId?.ToString(), p.ShareToken is not null, p.UpdatedAt)).ToList());
        });

        group.MapGet("/{pageId:guid}", async (Guid id, Guid pageId, ClaimsPrincipal user, AutobotsDbContext db, CancellationToken ct) =>
        {
            var page = await OwnedAsync(db, id, AccountId(user), pageId, ct);
            return Reply.Ok(new PageDto(
                page.Id.ToString(), page.Title, page.CurrentVersion, await ContentAsync(db, page, ct),
                page.BotId?.ToString(), page.ThreadId?.ToString(), page.ShareToken, page.UpdatedAt));
        });

        group.MapPost("/{pageId:guid}/share", async (Guid id, Guid pageId, Body<ShareRequest> request, ClaimsPrincipal user, AutobotsDbContext db, CancellationToken ct) =>
        {
            var page = await OwnedAsync(db, id, AccountId(user), pageId, ct);
            // A new link each time the page is shared, so a link that was turned off stays off.
            var token = request.Value.Shared ? page.ShareToken ?? Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24)) : null;
            await db.Pages.Where(p => p.Id == page.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.ShareToken, token), ct);
            return Reply.Ok(new { shareToken = token });
        });

        group.MapDelete("/{pageId:guid}", async (Guid id, Guid pageId, ClaimsPrincipal user, AutobotsDbContext db, IObjectStore store, CancellationToken ct) =>
        {
            var page = await OwnedAsync(db, id, AccountId(user), pageId, ct);
            await PageStore.DeleteAsync(db, store, page.Id, ct);
            return Results.NoContent();
        });

        group.MapGet("/{pageId:guid}/pictures/{name}", async (Guid id, Guid pageId, string name, ClaimsPrincipal user, AutobotsDbContext db, IObjectStore store, CancellationToken ct) =>
        {
            var page = await OwnedAsync(db, id, AccountId(user), pageId, ct);
            return await PictureAsync(store, page.Id, name, ct);
        });

        var shared = app.MapGroup("/api/public/pages/{token}").AddEndpointFilter(ClientErrors);
        shared.MapGet("/", async (string token, AutobotsDbContext db, CancellationToken ct) =>
        {
            var page = await SharedAsync(db, token, ct);
            return Reply.Ok(new PageDto(page.Id.ToString(), page.Title, page.CurrentVersion, await ContentAsync(db, page, ct), null, null, null, page.UpdatedAt));
        });
        shared.MapGet("/pictures/{name}", async (string token, string name, AutobotsDbContext db, IObjectStore store, CancellationToken ct) =>
            await PictureAsync(store, (await SharedAsync(db, token, ct)).Id, name, ct));
        return app;
    }

    private static async Task<Page> OwnedAsync(AutobotsDbContext db, Guid spaceId, Guid accountId, Guid pageId, CancellationToken ct) =>
        await db.Pages.AsNoTracking().FirstOrDefaultAsync(p => p.Id == pageId && p.SpaceId == spaceId && p.AccountId == accountId, ct)
        ?? throw new NotFoundException("The page was not found.");

    private static async Task<Page> SharedAsync(AutobotsDbContext db, string token, CancellationToken ct) =>
        token.Length is > 0 and <= 100
            ? await db.Pages.AsNoTracking().FirstOrDefaultAsync(p => p.ShareToken == token, ct) ?? throw new NotFoundException("The page was not found.")
            : throw new NotFoundException("The page was not found.");

    private static Task<string> ContentAsync(AutobotsDbContext db, Page page, CancellationToken ct) =>
        db.PageVersions.Where(v => v.PageId == page.Id && v.Version == page.CurrentVersion).Select(v => v.Content).FirstAsync(ct);

    private static async Task<IResult> PictureAsync(IObjectStore store, Guid pageId, string name, CancellationToken ct)
    {
        if (!PageStore.PictureName().IsMatch(name) || await store.OpenAsync(PageStore.PictureKey(pageId, name), ct) is not { } content)
        {
            throw new NotFoundException("The picture was not found.");
        }

        return Results.Stream(content, "image/webp");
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
