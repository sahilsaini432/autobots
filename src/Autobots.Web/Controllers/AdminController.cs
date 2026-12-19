using Autobots.Web.Models;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace Autobots.Web.Controllers;

/// <summary>The admin area of the install. Only an admin opens it; the API checks the same right on each call.</summary>
public sealed class AdminController(IApiClient api, IAdminApiClient admin) : Controller
{
    [HttpGet("/admin")]
    public Task<IActionResult> Index(CancellationToken cancellationToken) => Tab("accounts", null, cancellationToken);

    [HttpGet("/admin/{tab}")]
    public async Task<IActionResult> Tab(string tab, string? q, CancellationToken cancellationToken)
    {
        var (me, denied) = await GateAsync(cancellationToken);
        if (denied is not null)
        {
            return denied;
        }

        return await PageAsync(tab, me, q, null, cancellationToken);
    }

    [HttpPost("/admin/accounts/{id:guid}/admin")]
    public async Task<IActionResult> SetAdmin(Guid id, bool isAdmin, CancellationToken cancellationToken)
    {
        var (me, denied) = await GateAsync(cancellationToken);
        if (denied is not null)
        {
            return denied;
        }

        var error = await admin.SetAdminAsync(id, isAdmin, cancellationToken);
        return error is null ? Redirect("/admin/accounts") : await PageAsync("accounts", me, null, error, cancellationToken);
    }

    [HttpPost("/admin/experiments/{key}")]
    public async Task<IActionResult> SetExperiment(string key, bool enabled, CancellationToken cancellationToken)
    {
        var (me, denied) = await GateAsync(cancellationToken);
        if (denied is not null)
        {
            return denied;
        }

        var error = await admin.SetExperimentAsync(key, enabled, cancellationToken);
        return error is null ? Redirect("/admin/experiments") : await PageAsync("experiments", me, null, error, cancellationToken);
    }

    /// <summary>A signed-out person goes to the sign-in page. A signed-in account that is not an admin gets 403.</summary>
    private async Task<(AccountInfo Me, IActionResult? Denied)> GateAsync(CancellationToken cancellationToken) =>
        await api.GetMeAsync(cancellationToken) switch
        {
            null => (null!, Redirect("/sign-in")),
            { IsAdmin: false } me => (me, StatusCode(StatusCodes.Status403Forbidden, "Only an admin can open this page.")),
            var me => (me, null),
        };

    private async Task<IActionResult> PageAsync(string tab, AccountInfo me, string? search, string? error, CancellationToken cancellationToken)
    {
        var page = new AdminPage(tab, me.Id, search, error);
        page = tab switch
        {
            "accounts" => page with { Accounts = await admin.ListAccountsAsync(search, cancellationToken) },
            "spaces" => page with { Spaces = await admin.ListSpacesAsync(search, cancellationToken) },
            "runs" => page with { Runs = await admin.ListRunsAsync(search, cancellationToken) },
            "computers" => page with { Computers = await admin.ListComputersAsync(cancellationToken) },
            "experiments" => page with { Experiments = await admin.ListExperimentsAsync(cancellationToken) },
            _ => page with { Tab = "" },
        };
        if (page.Tab.Length == 0)
        {
            return NotFound();
        }

        ViewData["SignedIn"] = true;
        ViewData["Title"] = "Admin";
        return View("Index", page);
    }
}
