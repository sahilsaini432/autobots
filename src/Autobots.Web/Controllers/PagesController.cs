using Autobots.Web.Models;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace Autobots.Web.Controllers;

/// <summary>The pages that bots made: a list, a full-screen view with the chat below, and the public view of a share link.</summary>
public sealed class PagesController(IApiClient api, IPageApiClient pages) : Controller
{
    [HttpGet("/pages")]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        ViewData["SignedIn"] = true;
        ViewData["Title"] = "Pages";
        return View("Index", new PageListPage(await pages.ListAsync(space, cancellationToken)));
    }

    [HttpGet("/pages/{id:guid}")]
    public async Task<IActionResult> Show(Guid id, CancellationToken cancellationToken) => await ViewAsync(id, "Show", null, cancellationToken);

    /// <summary>The page body as an HTML fragment. The view reads it again after each signal of its chat.</summary>
    [HttpGet("/pages/{id:guid}/content")]
    public async Task<IActionResult> Content(Guid id, CancellationToken cancellationToken) => await ViewAsync(id, "_Content", null, cancellationToken);

    [HttpPost("/pages/{id:guid}/share")]
    public async Task<IActionResult> Share(Guid id, bool shared, CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        var error = await pages.ShareAsync(space, id, shared, cancellationToken);
        return error is null ? Redirect($"/pages/{id}") : await ViewAsync(id, "Show", error, cancellationToken);
    }

    [HttpPost("/pages/{id:guid}/delete")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        var error = await pages.DeleteAsync(space, id, cancellationToken);
        return error is null ? Redirect("/pages") : await ViewAsync(id, "Show", error, cancellationToken);
    }

    [HttpGet("/pages/{id:guid}/pictures/{name}")]
    public async Task<IActionResult> Picture(Guid id, string name, CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return Unauthorized();
        }

        return await pages.OpenPictureAsync(space, id, null, name, cancellationToken) is { } content
            ? File(content, "image/webp")
            : NotFound();
    }

    /// <summary>A shared page. Anyone with the link reads it without sign-in.</summary>
    [HttpGet("/p/{token}")]
    public async Task<IActionResult> Shared(string token, CancellationToken cancellationToken)
    {
        if (await pages.GetSharedAsync(token, cancellationToken) is not { } page)
        {
            return NotFound();
        }

        ViewData["Title"] = page.Title;
        // A shared page is not for search engines.
        Response.Headers["X-Robots-Tag"] = "noindex";
        return View("Show", new PageView(page.Id, page.Title, page.Version, PageMarkdown.ToHtml(page.Content, $"/p/{token}/pictures/"), null, null, null, Public: true));
    }

    [HttpGet("/p/{token}/pictures/{name}")]
    public async Task<IActionResult> SharedPicture(string token, string name, CancellationToken cancellationToken) =>
        await pages.OpenPictureAsync(null, null, token, name, cancellationToken) is { } content
            ? File(content, "image/webp")
            : NotFound();

    private async Task<IActionResult> ViewAsync(Guid id, string view, string? error, CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return view == "Show" ? Redirect("/sign-in") : Unauthorized();
        }

        if (await pages.GetAsync(space, id, cancellationToken) is not { } page)
        {
            return NotFound();
        }

        var shareUrl = page.ShareToken is { } token ? $"{Request.Scheme}://{Request.Host}/p/{token}" : null;
        var model = new PageView(
            page.Id, page.Title, page.Version, PageMarkdown.ToHtml(page.Content, $"/pages/{page.Id}/pictures/"),
            page.ThreadId, shareUrl, page.ThreadId is { } thread ? $"thread:{thread:D}" : null, Public: false, error);
        if (view == "_Content")
        {
            return PartialView(view, model);
        }

        ViewData["SignedIn"] = true;
        ViewData["Title"] = page.Title;
        return View(view, model);
    }
}
