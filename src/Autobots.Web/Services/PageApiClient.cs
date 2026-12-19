namespace Autobots.Web.Services;

/// <summary>Calls the page API with the cookie session of the current browser request.</summary>
public sealed class PageApiClient(HttpClient http, IHttpContextAccessor accessor) : IPageApiClient
{
    private sealed record SummaryDto(Guid Id, string Title, int Version, Guid? BotId, Guid? ThreadId, bool Shared, DateTimeOffset UpdatedAt);

    private sealed record PageDto(Guid Id, string Title, int Version, string Content, Guid? ThreadId, string? ShareToken, DateTimeOffset UpdatedAt);

    public async Task<IReadOnlyList<PageSummaryInfo>> ListAsync(Guid spaceId, CancellationToken cancellationToken) =>
        (await ApiCalls.ReadAsync<List<SummaryDto>>(http, accessor, $"/api/spaces/{spaceId}/pages", cancellationToken))?
            .Select(p => new PageSummaryInfo(p.Id, p.Title, p.Version, p.BotId, p.ThreadId, p.Shared, p.UpdatedAt)).ToList() ?? [];

    public async Task<PageInfo?> GetAsync(Guid spaceId, Guid pageId, CancellationToken cancellationToken) =>
        Map(await ApiCalls.ReadAsync<PageDto>(http, accessor, $"/api/spaces/{spaceId}/pages/{pageId}", cancellationToken));

    public async Task<PageInfo?> GetSharedAsync(string token, CancellationToken cancellationToken) =>
        Map(await ApiCalls.ReadAsync<PageDto>(http, accessor, $"/api/public/pages/{Uri.EscapeDataString(token)}", cancellationToken));

    public Task<string?> ShareAsync(Guid spaceId, Guid pageId, bool isShared, CancellationToken cancellationToken) =>
        ApiCalls.ChangeAsync(http, accessor, HttpMethod.Post, $"/api/spaces/{spaceId}/pages/{pageId}/share", new { shared = isShared }, cancellationToken);

    public Task<string?> DeleteAsync(Guid spaceId, Guid pageId, CancellationToken cancellationToken) =>
        ApiCalls.ChangeAsync(http, accessor, HttpMethod.Delete, $"/api/spaces/{spaceId}/pages/{pageId}", null, cancellationToken);

    public async Task<Stream?> OpenPictureAsync(Guid? spaceId, Guid? pageId, string? token, string name, CancellationToken cancellationToken)
    {
        var path = token is not null
            ? $"/api/public/pages/{Uri.EscapeDataString(token)}/pictures/{Uri.EscapeDataString(name)}"
            : $"/api/spaces/{spaceId}/pages/{pageId}/pictures/{Uri.EscapeDataString(name)}";
        var response = await ApiCalls.SendAsync(http, accessor, HttpMethod.Get, path, null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            response.Dispose();
            return null;
        }

        return await response.Content.ReadAsStreamAsync(cancellationToken);
    }

    private static PageInfo? Map(PageDto? page) =>
        page is null ? null : new PageInfo(page.Id, page.Title, page.Version, page.Content, page.ThreadId, page.ShareToken, page.UpdatedAt);
}
