using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace Autobots.Web.Controllers;

/// <summary>The page where a person allows the CLI to use their account.</summary>
public sealed class DeviceController(IApiClient api, IDeviceApiClient devices) : Controller
{
    [HttpGet("/device")]
    public async Task<IActionResult> Index(string? code, CancellationToken cancellationToken)
    {
        if (await api.GetMeAsync(cancellationToken) is null)
        {
            return Redirect("/sign-in");
        }

        return Page(code, null, null);
    }

    [HttpPost("/device")]
    public async Task<IActionResult> Decide(string? code, bool allow, CancellationToken cancellationToken)
    {
        if (await api.GetMeAsync(cancellationToken) is null)
        {
            return Redirect("/sign-in");
        }

        var error = await devices.DecideAsync(code ?? "", allow, cancellationToken);
        return error is not null
            ? Page(code, error, null)
            : Page(null, null, allow ? "The CLI is signed in. You can close this page." : "The sign-in was denied.");
    }

    private ViewResult Page(string? code, string? error, string? done)
    {
        ViewData["SignedIn"] = true;
        ViewData["Title"] = "Sign in the CLI";
        ViewData["Code"] = code;
        ViewData["Error"] = error;
        ViewData["Done"] = done;
        return View("Index");
    }
}
