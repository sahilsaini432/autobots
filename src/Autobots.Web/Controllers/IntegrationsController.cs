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

        return await ListAsync(space, null, null, cancellationToken);
    }

    /// <summary>A search result opens this form with the address and the auth mode filled in.</summary>
    [HttpGet("/integrations/new")]
    public async Task<IActionResult> New(string? type, string? name, string? url, string? authMode, string? headerName, CancellationToken cancellationToken) =>
        await BotSpaces.CurrentAsync(api, Request, cancellationToken) is null
            ? Redirect("/sign-in")
            : Form(new IntegrationInput(null, name ?? "", url ?? "", null, authMode, headerName, Type: Kind(type)), null);

    [HttpGet("/integrations/import")]
    public async Task<IActionResult> Import(CancellationToken cancellationToken) =>
        await BotSpaces.CurrentAsync(api, Request, cancellationToken) is null ? Redirect("/sign-in") : ImportView(new IntegrationImportPage());

    [HttpPost("/integrations/import")]
    public async Task<IActionResult> Import(string? source, CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        var text = source?.Trim() ?? "";
        return ImportView(new IntegrationImportPage(text, await integrations.ImportFromGitHubAsync(space, text, cancellationToken)));
    }

    private ViewResult ImportView(IntegrationImportPage page)
    {
        ViewData["SignedIn"] = true;
        ViewData["Title"] = "Import from GitHub";
        return View("Import", page);
    }

    [HttpGet("/integrations/search")]
    public async Task<IActionResult> Search(string? q, CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        if (!await integrations.DomainSearchAsync(space, cancellationToken))
        {
            return NotFound();
        }

        ViewData["SignedIn"] = true;
        ViewData["Title"] = "Search by domain";
        var query = (q ?? "").Trim();
        if (query.Length == 0)
        {
            return View("Search", new IntegrationSearchPage("", []));
        }

        var result = await integrations.SearchCatalogAsync(space, query, cancellationToken);
        return View("Search", new IntegrationSearchPage(query, result.Results, result.Error));
    }

    [HttpGet("/integrations/{id:guid}")]
    public async Task<IActionResult> Detail(Guid id, CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        return await DetailAsync(space, id, null, null, null, cancellationToken);
    }

    [HttpPost("/integrations")]
    public async Task<IActionResult> Create(
        string? catalogId, string? name, string? url, string? accessToken, string? authMode, string? headerName, string? headerValue,
        string? oauthClientId, string? oauthClientSecret, string? type, string? command, string? environment, CancellationToken cancellationToken)
    {
        if (await BotSpaces.CurrentAsync(api, Request, cancellationToken) is not { } space)
        {
            return Redirect("/sign-in");
        }

        if (Kind(type) == "computer")
        {
            var draft = new IntegrationInput(null, (name ?? "").Trim(), "", null, Type: "computer", Command: command ?? "");
            if (!CommandLine.TrySplit(command, out var program, out var args, out var splitError))
            {
                return Form(draft, splitError);
            }

            if (!CommandLine.TryReadEnvironment(environment, out var env, out var envError))
            {
                return Form(draft, envError);
            }

            var computerInput = new IntegrationInput(null, draft.Name, "", null, Type: "computer", Command: program, Args: args, Env: env);
            var computerResult = await integrations.CreateAsync(space, computerInput, cancellationToken);
            return computerResult.Succeeded
                ? Redirect("/integrations")
                : Form(computerInput with { Env = null }, computerResult.Error);
        }

        var input = new IntegrationInput(catalogId, (name ?? "").Trim(), (url ?? "").Trim(), accessToken, authMode, headerName, headerValue, oauthClientId, oauthClientSecret, Kind(type));
        var result = await integrations.CreateAsync(space, input, cancellationToken);
        if (result.Succeeded)
        {
            return Redirect("/integrations");
        }

        // A secret never goes back into the page.
        return string.IsNullOrEmpty(catalogId)
            ? Form(input with { AccessToken = null, HeaderValue = null, OAuthClientSecret = null, Env = null }, result.Error)
            : await ListAsync(space, result.Error, null, cancellationToken);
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

        return await DetailAsync(space, id, result, null, null, cancellationToken);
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
            return await DetailAsync(space, id, null, "The access was not allowed.", null, cancellationToken);
        }

        var result = await integrations.CompleteOAuthAsync(space, id, code, cancellationToken);
        return result.Succeeded
            ? await DetailAsync(space, id, null, null, "Access allowed. Test the integration to see its tools.", cancellationToken)
            : await DetailAsync(space, id, null, result.Error, null, cancellationToken);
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

        return Redirect($"/integrations/{id}");
    }

    private static string Kind(string? type) => type is "openapi" or "graphql" or "computer" ? type : "mcp";

    private async Task<IActionResult> ListAsync(Guid space, string? error, string? notice, CancellationToken cancellationToken)
    {
        var rows = (await integrations.ListAsync(space, cancellationToken)).Select(i => new IntegrationRow(i)).ToList();
        ViewData["SignedIn"] = true;
        ViewData["Title"] = "Integrations";
        return View("Index", new IntegrationListPage(
            rows, await integrations.CatalogAsync(space, cancellationToken), await bots.ListAsync(space, cancellationToken), error, notice,
            await integrations.DomainSearchAsync(space, cancellationToken)));
    }

    private ViewResult Form(IntegrationInput? draft, string? error)
    {
        ViewData["SignedIn"] = true;
        ViewData["Title"] = draft?.Type == "computer" ? "Add an MCP server for the computer" : "Add an MCP server";
        return View("New", new IntegrationFormPage(draft, error));
    }

    private async Task<IActionResult> DetailAsync(Guid space, Guid id, IntegrationTestInfo? tested, string? error, string? notice, CancellationToken cancellationToken)
    {
        if ((await integrations.ListAsync(space, cancellationToken)).FirstOrDefault(i => i.Id == id) is not { } integration)
        {
            return NotFound();
        }

        ViewData["SignedIn"] = true;
        ViewData["Title"] = integration.Name;
        return View("Detail", new IntegrationDetailPage(integration, await bots.ListAsync(space, cancellationToken), tested, error, notice));
    }
}
