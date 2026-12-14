using Autobots.Web.Models;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace Autobots.Web.Controllers;

public sealed class AccountController(IApiClient api) : Controller
{
    [HttpGet("/sign-in")]
    public IActionResult SignIn() => View(new AuthPage());

    [HttpPost("/sign-in")]
    public async Task<IActionResult> SignIn(string? email, string? password, CancellationToken cancellationToken)
    {
        var result = await api.SignInAsync(email ?? "", password ?? "", cancellationToken);
        return result.Succeeded ? Done(result) : View(new AuthPage(email, Error: result.Error));
    }

    [HttpGet("/sign-up")]
    public IActionResult SignUp() => View(new AuthPage());

    [HttpPost("/sign-up")]
    public async Task<IActionResult> SignUp(string? name, string? email, string? password, CancellationToken cancellationToken)
    {
        var created = await api.SignUpAsync(email ?? "", password ?? "", name ?? "", cancellationToken);
        if (!created.Succeeded)
        {
            return View(new AuthPage(email, name, created.Error));
        }

        // Sign-up does not start a session, so sign in with the same details.
        var result = await api.SignInAsync(email ?? "", password ?? "", cancellationToken);
        return result.Succeeded ? Done(result) : View(new AuthPage(email, name, result.Error));
    }

    [HttpPost("/sign-out")]
    public async Task<IActionResult> SignOutNow(CancellationToken cancellationToken)
    {
        var result = await api.SignOutAsync(cancellationToken);
        Response.Cookies.Delete(HomeController.SpaceCookie);
        return Done(result, "/sign-in");
    }

    private RedirectResult Done(AuthResult result, string to = "/")
    {
        foreach (var cookie in result.SetCookies)
        {
            Response.Headers.Append("Set-Cookie", cookie);
        }

        return Redirect(to);
    }
}
