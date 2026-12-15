using Autobots.Web.Controllers;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace Autobots.Web.ViewComponents;

public sealed record SpaceSwitcherModel(IReadOnlyList<SpaceInfo> Spaces, Guid? CurrentId);

public sealed class SpaceSwitcherViewComponent(IApiClient api) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync()
    {
        var spaces = await api.GetSpacesAsync(HttpContext.RequestAborted);
        var saved = Guid.TryParse(Request.Cookies[HomeController.SpaceCookie], out var id) ? id : (Guid?)null;
        var current = spaces.FirstOrDefault(s => s.Id == saved) ?? (spaces.Count > 0 ? spaces[0] : null);
        return View(new SpaceSwitcherModel(spaces, current?.Id));
    }
}
