using Autobots.Web.Models;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace Autobots.Web.Controllers;

public sealed class HomeController(IApiClient api, IBotApiClient bots, IModelApiClient models) : Controller
{
    public const string SpaceCookie = "autobots_space";

    [HttpGet("/")]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        if (await api.GetMeAsync(cancellationToken) is not { } account)
        {
            return Redirect("/sign-in");
        }

        ViewData["SignedIn"] = true;
        var space = await BotSpaces.CurrentAsync(api, Request, cancellationToken);
        var list = space is { } id ? await bots.ListAsync(id, cancellationToken) : [];
        var needsModel = list.Count == 0 && (await models.ConnectionsAsync(cancellationToken)).Count == 0;
        return View(new BotListPage(list, string.IsNullOrWhiteSpace(account.Name) ? account.Email ?? "" : account.Name, needsModel));
    }

    [HttpGet("/offline")]
    public IActionResult Offline() => View();

    [HttpPost("/spaces/switch")]
    public async Task<IActionResult> SwitchSpace(Guid spaceId, CancellationToken cancellationToken)
    {
        var spaces = await api.GetSpacesAsync(cancellationToken);
        if (spaces.Any(s => s.Id == spaceId))
        {
            Response.Cookies.Append(SpaceCookie, spaceId.ToString(), new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Lax, MaxAge = TimeSpan.FromDays(365) });
        }

        Response.Headers["HX-Redirect"] = "/";
        return NoContent();
    }
}
