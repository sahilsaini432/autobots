using Autobots.Web.Controllers;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace Autobots.Web.ViewComponents;

public sealed record SpaceSwitcherModel(IReadOnlyList<SpaceInfo> Spaces, Guid? CurrentId, string Name);

public sealed class SpaceSwitcherViewComponent(IApiClient api) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync()
    {
        var spaces = await api.GetSpacesAsync(HttpContext.RequestAborted);
        var current = BotSpaces.Pick(spaces, Request);
        var account = await api.GetMeAsync(HttpContext.RequestAborted);
        return View(new SpaceSwitcherModel(spaces, current, account?.Name ?? ""));
    }
}
