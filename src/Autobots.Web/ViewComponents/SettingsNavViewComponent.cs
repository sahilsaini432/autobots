using Autobots.Web.Controllers;
using Autobots.Web.Models;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace Autobots.Web.ViewComponents;

public sealed record SettingsNavModel(IReadOnlyList<SettingsSection> Sections, string Current);

/// <summary>The left nav of the settings pages. It lists only the sections that this host and space support.</summary>
public sealed class SettingsNavViewComponent(IApiClient api, IComputerApiClient computers, INotificationApiClient notifications) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync(string current)
    {
        var token = HttpContext.RequestAborted;
        List<SettingsSection> sections = [SettingsSections.General, SettingsSections.Models];
        if (BotSpaces.Pick(await api.GetSpacesAsync(token), Request) is { } space)
        {
            if (await computers.GetSettingsAsync(space, token) is { Providers.Count: > 1 })
            {
                sections.Add(SettingsSections.Computers);
            }

            sections.Add(SettingsSections.Memory);
            if (await notifications.GetSettingsAsync(space, token) is not null)
            {
                sections.Add(SettingsSections.Notifications);
            }
        }

        return View(new SettingsNavModel(sections, current));
    }
}
