using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace Autobots.Web.Controllers;

/// <summary>The calls of <c>/js/push.js</c>. The page posts to the web app, which passes each call to the API.</summary>
public sealed class PushController(INotificationApiClient notifications) : Controller
{
    [HttpGet("/push/key")]
    public async Task<IActionResult> Key(CancellationToken cancellationToken) =>
        await notifications.GetPublicKeyAsync(cancellationToken) is { } key ? Json(new { publicKey = key }) : Unauthorized();

    [HttpPost("/push/subscribe")]
    public async Task<IActionResult> Subscribe([FromForm] string? endpoint, [FromForm] string? p256dh, [FromForm] string? auth, CancellationToken cancellationToken) =>
        await notifications.SubscribeAsync(endpoint ?? "", p256dh ?? "", auth ?? "", cancellationToken) is { } error
            ? BadRequest(new { error })
            : NoContent();

    [HttpPost("/push/unsubscribe")]
    public async Task<IActionResult> Unsubscribe([FromForm] string? endpoint, CancellationToken cancellationToken)
    {
        await notifications.UnsubscribeAsync(endpoint ?? "", cancellationToken);
        return NoContent();
    }
}
