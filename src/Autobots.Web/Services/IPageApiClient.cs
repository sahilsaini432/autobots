namespace Autobots.Web.Services;

public sealed record PageSummaryInfo(Guid Id, string Title, int Version, Guid? BotId, Guid? ThreadId, bool Shared, DateTimeOffset UpdatedAt);

/// <param name="ShareToken">Set while the page is shared, and only for its owner.</param>
public sealed record PageInfo(Guid Id, string Title, int Version, string Content, Guid? ThreadId, string? ShareToken, DateTimeOffset UpdatedAt);

/// <summary>The web reaches the page API only through this interface, so tests can use a fake.</summary>
public interface IPageApiClient
{
    Task<IReadOnlyList<PageSummaryInfo>> ListAsync(Guid spaceId, CancellationToken cancellationToken);

    /// <summary>A page of the signed-in account, or null.</summary>
    Task<PageInfo?> GetAsync(Guid spaceId, Guid pageId, CancellationToken cancellationToken);

    /// <summary>A shared page by its token, without sign-in, or null.</summary>
    Task<PageInfo?> GetSharedAsync(string token, CancellationToken cancellationToken);

    Task<string?> ShareAsync(Guid spaceId, Guid pageId, bool isShared, CancellationToken cancellationToken);

    Task<string?> DeleteAsync(Guid spaceId, Guid pageId, CancellationToken cancellationToken);

    /// <summary>Opens a picture of a page. <paramref name="token"/> reads a shared page; otherwise the session reads it.</summary>
    Task<Stream?> OpenPictureAsync(Guid? spaceId, Guid? pageId, string? token, string name, CancellationToken cancellationToken);
}
