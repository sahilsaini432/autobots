using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace Autobots.Web.Controllers;

/// <summary>JSON endpoints for the passkey scripts. The browser cannot call the API, so the web passes each call on and returns the answer.</summary>
public sealed class PasskeysController(ISecurityApi security) : Controller
{
    [HttpPost("/passkeys/creation-options")]
    public async Task<IActionResult> CreationOptions(CancellationToken cancellationToken) =>
        Pass(await security.PasskeyCreationOptionsAsync(cancellationToken));

    [HttpPost("/passkeys/register")]
    public async Task<IActionResult> Register([FromForm] string? credential, [FromForm] string? name, CancellationToken cancellationToken) =>
        string.IsNullOrWhiteSpace(credential)
            ? BadRequest()
            : Pass(await security.RegisterPasskeyAsync(credential, name, cancellationToken));

    [HttpPost("/passkeys/request-options")]
    public async Task<IActionResult> RequestOptions(CancellationToken cancellationToken) =>
        Pass(await security.PasskeyRequestOptionsAsync(cancellationToken));

    [HttpPost("/passkeys/sign-in")]
    public async Task<IActionResult> SignIn([FromForm] string? credential, CancellationToken cancellationToken) =>
        string.IsNullOrWhiteSpace(credential)
            ? BadRequest()
            : Pass(await security.PasskeySignInAsync(credential, cancellationToken));

    private ContentResult Pass(ProxyResult result)
    {
        foreach (var cookie in result.SetCookies)
        {
            Response.Headers.Append("Set-Cookie", cookie);
        }

        return new ContentResult { StatusCode = result.Status, Content = result.Body, ContentType = "application/json" };
    }
}
