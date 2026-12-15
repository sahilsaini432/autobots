using Autobots.Web.Models;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace Autobots.Web.Controllers;

public sealed class IntegrationsController(IApiClient api, IBotApiClient bots, IIntegrationApiClient integrations) : Controller
{
    [HttpGet("/integrations")]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        return await PageAsync(space, null, null, null, null, cancellationToken);
    }

    [HttpPost("/integrations")]
    public async Task<IActionResult> Create(string? catalogId, string? name, string? url, string? accessToken, CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        var input = new IntegrationInput(catalogId, (name ?? "").Trim(), (url ?? "").Trim(), accessToken);
        var result = await integrations.CreateAsync(space, input, cancellationToken);
        return result.Succeeded ? Redirect("/integrations") : await PageAsync(space, input with { AccessToken = null }, result.Error, null, null, cancellationToken);
    }

    /// <summary>Tests the connection. A server that needs OAuth sends the browser to the page where the person allows the access.</summary>
    [HttpPost("/integrations/{id:guid}/test")]
    public async Task<IActionResult> Test(Guid id, CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        var result = await integrations.TestAsync(space, id, cancellationToken);
        if (result is null)
        {
            return NotFound();
        }

        if (result.Status == "needs-auth" && Uri.TryCreate(result.AuthorizationUrl, UriKind.Absolute, out var authorization) && authorization.Scheme is "http" or "https")
        {
            return Redirect(authorization.ToString());
        }

        return await PageAsync(space, null, null, null, (id, result), cancellationToken);
    }

    /// <summary>The OAuth server sends the person back here with a code.</summary>
    [HttpGet("/integrations/{id:guid}/oauth/callback")]
    public async Task<IActionResult> Callback(Guid id, string? code, string? error, CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        if (string.IsNullOrEmpty(code))
        {
            return await PageAsync(space, null, "The access was not allowed.", null, null, cancellationToken);
        }

        var result = await integrations.CompleteOAuthAsync(space, id, code, cancellationToken);
        return result.Succeeded
            ? await PageAsync(space, null, null, "Access allowed. Test the integration to see its tools.", null, cancellationToken)
            : await PageAsync(space, null, result.Error, null, null, cancellationToken);
    }

    [HttpPost("/integrations/{id:guid}/delete")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        var result = await integrations.DeleteAsync(space, id, cancellationToken);
        return result.Missing ? NotFound() : Redirect("/integrations");
    }

    /// <summary>Saves which bots use the integration. A bot without a mark does not use it.</summary>
    [HttpPost("/integrations/{id:guid}/bots")]
    public async Task<IActionResult> SetBots(Guid id, Guid[]? botIds, CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        var current = (await integrations.ListAsync(space, cancellationToken)).FirstOrDefault(i => i.Id == id);
        if (current is null)
        {
            return NotFound();
        }

        var wanted = botIds ?? [];
        foreach (var bot in await bots.ListAsync(space, cancellationToken))
        {
            var want = wanted.Contains(bot.Id);
            if (want != current.BotIds.Contains(bot.Id))
            {
                await integrations.SetAttachedAsync(space, bot.Id, id, want, cancellationToken);
            }
        }

        return Redirect("/integrations");
    }

    private async Task<IActionResult> PageAsync(
        Guid space, IntegrationInput? draft, string? error, string? notice, (Guid Id, IntegrationTestInfo Result)? tested, CancellationToken cancellationToken)
    {
        var rows = (await integrations.ListAsync(space, cancellationToken))
            .Select(i => new IntegrationRow(i, tested is { } t && t.Id == i.Id ? t.Result : null))
            .ToList();
        ViewData["SignedIn"] = true;
        ViewData["Title"] = "Integrations";
        return View("Index", new IntegrationListPage(
            rows, await integrations.CatalogAsync(space, cancellationToken), await bots.ListAsync(space, cancellationToken), draft, error, notice));
    }
}
