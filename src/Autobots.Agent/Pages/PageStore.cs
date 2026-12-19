using System.Text.RegularExpressions;
using Autobots.Agent.Tools;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Autobots.Data.Storage;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Agent.Pages;

/// <summary>Makes and changes the pages of a chat, and keeps their pictures in the object store.</summary>
public static partial class PageStore
{
    public const int MaxTitle = 120;
    public const int MaxContent = 200_000;
    public const int MaxPictures = 24;

    /// <summary>The name of a picture: lowercase letters, digits and dashes.</summary>
    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,39}$")]
    public static partial Regex PictureName();

    /// <summary>The folder of the pictures of a page in the object store.</summary>
    public static string PicturesPrefix(Guid pageId) => $"pages/{pageId:N}/pictures/";

    public static string PictureKey(Guid pageId, string name) => $"{PicturesPrefix(pageId)}{name}.webp";

    public static async Task<Page> CreateAsync(AutobotsDbContext db, ToolContext context, string? title, string? content, CancellationToken cancellationToken)
    {
        var page = new Page
        {
            SpaceId = context.SpaceId,
            BotId = context.BotId,
            AccountId = context.AccountId,
            ThreadId = context.ThreadId,
            Title = ValidTitle(title),
            CurrentVersion = 1,
        };
        db.Pages.Add(page);
        db.PageVersions.Add(new PageVersion { PageId = page.Id, Version = 1, Content = ValidContent(content) });
        await db.SaveChangesAsync(cancellationToken);
        return page;
    }

    /// <summary>Saves a new version of a page. Two updates at the same time each get their own version number.</summary>
    public static Task<Page> UpdateAsync(AutobotsDbContext db, ToolContext context, Guid pageId, string? title, string? content, CancellationToken cancellationToken)
    {
        var text = ValidContent(content);
        var newTitle = title is null ? null : ValidTitle(title);
        return db.Database.CreateExecutionStrategy().ExecuteAsync(ct => UpdateCoreAsync(db, context, pageId, newTitle, text, ct), cancellationToken);
    }

    private static async Task<Page> UpdateCoreAsync(AutobotsDbContext db, ToolContext context, Guid pageId, string? newTitle, string text, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var page = await db.Pages.FromSql($"SELECT * FROM pages WHERE id = {pageId} FOR UPDATE").FirstOrDefaultAsync(cancellationToken);
        if (page is null || page.SpaceId != context.SpaceId || page.AccountId != context.AccountId)
        {
            throw new ToolInputException("No page of this chat has this id.");
        }

        page.CurrentVersion++;
        page.UpdatedAt = DateTimeOffset.UtcNow;
        page.Title = newTitle ?? page.Title;
        db.PageVersions.Add(new PageVersion { PageId = page.Id, Version = page.CurrentVersion, Content = text });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return page;
    }

    /// <summary>Finds a page of the person of the chat, with its current content.</summary>
    public static async Task<(Page Page, string Content)> ReadAsync(AutobotsDbContext db, ToolContext context, Guid pageId, CancellationToken cancellationToken)
    {
        var page = await db.Pages.AsNoTracking().FirstOrDefaultAsync(p => p.Id == pageId && p.SpaceId == context.SpaceId && p.AccountId == context.AccountId, cancellationToken)
            ?? throw new ToolInputException("No page of this chat has this id.");
        var content = await db.PageVersions.Where(v => v.PageId == pageId && v.Version == page.CurrentVersion).Select(v => v.Content).FirstAsync(cancellationToken);
        return (page, content);
    }

    /// <summary>Deletes a page with its versions and its pictures.</summary>
    public static async Task DeleteAsync(AutobotsDbContext db, IObjectStore store, Guid pageId, CancellationToken cancellationToken)
    {
        await db.Pages.Where(p => p.Id == pageId).ExecuteDeleteAsync(cancellationToken);
        await store.DeletePrefixAsync(PicturesPrefix(pageId), cancellationToken);
    }

    private static string ValidTitle(string? title)
    {
        var text = title?.Trim();
        return string.IsNullOrEmpty(text) || text.Length > MaxTitle
            ? throw new ToolInputException($"The title must have 1 to {MaxTitle} characters.")
            : text;
    }

    private static string ValidContent(string? content) =>
        string.IsNullOrWhiteSpace(content) || content.Length > MaxContent
            ? throw new ToolInputException($"The content must have 1 to {MaxContent} characters of Markdown.")
            : content;
}
