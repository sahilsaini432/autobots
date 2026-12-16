using Autobots.Agent.Computers;
using Autobots.Agent.Tools;
using Autobots.Data.Persistence;
using Autobots.Data.Storage;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;

namespace Autobots.Agent.Pages;

/// <summary>Makes a new page. The chat shows the call as a page card.</summary>
public sealed class PageCreateTool : ITool
{
    public ToolDefinition Definition => PageCreateDefinition.Value;

    public bool IsAvailable => true;

    public async Task<ToolOutput> RunAsync(JObject arguments, ToolContext context, CancellationToken cancellationToken)
    {
        var db = context.Services.GetRequiredService<AutobotsDbContext>();
        var page = await PageStore.CreateAsync(db, context, (string?)arguments["title"], (string?)arguments["content"], cancellationToken);
        return PageResults.Saved(page.Id, page.CurrentVersion, page.Title);
    }
}

/// <summary>Saves a new version of a page of the chat. The page keeps its link.</summary>
public sealed class PageUpdateTool : ITool
{
    public ToolDefinition Definition => PageUpdateDefinition.Value;

    public bool IsAvailable => true;

    public async Task<ToolOutput> RunAsync(JObject arguments, ToolContext context, CancellationToken cancellationToken)
    {
        var db = context.Services.GetRequiredService<AutobotsDbContext>();
        var page = await PageStore.UpdateAsync(db, context, PageResults.IdOf(arguments), (string?)arguments["title"], (string?)arguments["content"], cancellationToken);
        return PageResults.Saved(page.Id, page.CurrentVersion, page.Title);
    }
}

/// <summary>Reads the current Markdown of a page, so the model can change it.</summary>
public sealed class PageReadTool : ITool
{
    public ToolDefinition Definition => PageReadDefinition.Value;

    public bool IsAvailable => true;

    public async Task<ToolOutput> RunAsync(JObject arguments, ToolContext context, CancellationToken cancellationToken)
    {
        var db = context.Services.GetRequiredService<AutobotsDbContext>();
        var (page, content) = await PageStore.ReadAsync(db, context, PageResults.IdOf(arguments), cancellationToken);
        var pictures = await context.Services.GetRequiredService<IObjectStore>().ListAsync(PageStore.PicturesPrefix(page.Id), cancellationToken);
        var names = pictures.Select(k => Path.GetFileNameWithoutExtension(k)).ToList();
        return $"Title: {page.Title}\nVersion: {page.CurrentVersion}\nPictures: {(names.Count == 0 ? "none" : string.Join(", ", names))}\n\n{content}";
    }
}

/// <summary>Adds a picture to a page from a web address or from a file on the bot computer.</summary>
public sealed class PagePictureTool(WebToolOptions options) : ITool, IDisposable
{
    private readonly HttpClient _http = WebFetchTool.CreatePublicClient(options, "Autobots/1.0 (+page_picture)");

    public ToolDefinition Definition => PagePictureDefinition.Value;

    public bool IsAvailable => true;

    public async Task<ToolOutput> RunAsync(JObject arguments, ToolContext context, CancellationToken cancellationToken)
    {
        var db = context.Services.GetRequiredService<AutobotsDbContext>();
        var (page, _) = await PageStore.ReadAsync(db, context, PageResults.IdOf(arguments), cancellationToken);
        var name = ((string?)arguments["name"])?.Trim().ToLowerInvariant() ?? "";
        if (!PageStore.PictureName().IsMatch(name))
        {
            throw new ToolInputException("The name must have 1 to 40 lowercase letters, digits or dashes.");
        }

        var store = context.Services.GetRequiredService<IObjectStore>();
        var key = PageStore.PictureKey(page.Id, name);
        var existing = await store.ListAsync(PageStore.PicturesPrefix(page.Id), cancellationToken);
        if (!existing.Contains(key) && existing.Count >= PageStore.MaxPictures)
        {
            throw new ToolInputException($"A page holds at most {PageStore.MaxPictures} pictures. Replace one by its name.");
        }

        var source = await SourceAsync(arguments, context, cancellationToken);
        using var webp = new MemoryStream(PagePictures.ToWebP(source));
        await store.PutAsync(key, webp, cancellationToken);
        return $"Saved the picture {name}. Show it in the page with ![description](picture:{name}).";
    }

    public void Dispose() => _http.Dispose();

    private async Task<byte[]> SourceAsync(JObject arguments, ToolContext context, CancellationToken cancellationToken)
    {
        var url = ((string?)arguments["url"])?.Trim();
        var path = ((string?)arguments["path"])?.Trim();
        if (string.IsNullOrEmpty(url) == string.IsNullOrEmpty(path))
        {
            throw new ToolInputException("Give either url or path.");
        }

        if (!string.IsNullOrEmpty(path))
        {
            var computers = context.Services.GetRequiredService<ComputerService>();
            var computer = await computers.OpenAsync(context.BotId, cancellationToken);
            try
            {
                return await SandboxFiles.ReadBytesAsync(computer.Provider, computer.Handle, path, PagePictures.MaxSourceBytes, cancellationToken);
            }
            finally
            {
                await computers.TouchAsync(computer.ComputerId, CancellationToken.None);
            }
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https"))
        {
            throw new ToolInputException("The url must be a full address that starts with http:// or https://.");
        }

        try
        {
            using var response = await _http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new ToolInputException($"The image address answered with status {(int)response.StatusCode}.");
            }

            if (response.Content.Headers.ContentLength > PagePictures.MaxSourceBytes)
            {
                throw new ToolInputException("The image is larger than 20 MB.");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, cancellationToken);
            return buffer.Length > PagePictures.MaxSourceBytes ? throw new ToolInputException("The image is larger than 20 MB.") : buffer.ToArray();
        }
        catch (HttpRequestException e)
        {
            throw new ToolInputException($"The image could not be fetched: {e.InnerException?.Message ?? e.Message}");
        }
    }
}

/// <summary>The text of a page result. The web app finds the page id in it to show a page card.</summary>
public static class PageResults
{
    public static string Saved(Guid pageId, int version, string title) => $"Saved page {pageId:D} (version {version}): {title}";

    public static Guid IdOf(JObject arguments) =>
        Guid.TryParse((string?)arguments["page_id"], out var id) ? id : throw new ToolInputException("The page_id is not a page id.");
}
