using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Autobots.Auth;
using Autobots.Auth.Spaces;
using Autobots.Serialization;

namespace Autobots.Api.Screens;

/// <summary>The body of the internal screen-target check of the web app.</summary>
/// <param name="Path">The screen route path the browser asked for.</param>
/// <param name="Query">The query string of the request, or null.</param>
public sealed record ScreenTargetRequest(string Path, string? Query);

public static class ScreenExtensions
{
    public static IServiceCollection AddScreens(this IServiceCollection services) => services.AddScoped<ScreenService>();

    /// <summary>Maps the screen routes under <c>/api/spaces/{id}/bots/{botId}/screen</c> and the internal check of the web app.</summary>
    public static IEndpointRouteBuilder MapScreens(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/spaces/{id:guid}/bots/{botId:guid}/screen")
            .RequireAuthorization(SpacePolicies.Member)
            .AddEndpointFilter(ClientErrors);
        group.MapGet("/url", async (Guid id, Guid botId, ClaimsPrincipal user, ScreenService service, CancellationToken ct, bool wake = true) =>
            await service.ViewAsync(id, botId, AccountId(user), wake, ct) is { } view ? Reply.Ok(view) : Results.NoContent());
        group.MapPost("/takeover", async (Guid id, Guid botId, ClaimsPrincipal user, ScreenService service, CancellationToken ct) =>
            Reply.Ok(await service.TakeoverAsync(id, botId, AccountId(user), ct)));
        group.MapPost("/terminal", async (Guid id, Guid botId, ClaimsPrincipal user, ScreenService service, CancellationToken ct) =>
            Reply.Ok(await service.TerminalAsync(id, botId, AccountId(user), ct)));
        group.MapPost("/release", async (Guid id, Guid botId, ClaimsPrincipal user, ScreenService service, CancellationToken ct) =>
            Reply.Ok(await service.ReleaseAsync(id, botId, AccountId(user), ct)));
        group.MapPost("/renew", async (Guid id, Guid botId, ClaimsPrincipal user, ScreenService service, CancellationToken ct) =>
        {
            await service.RenewAsync(id, botId, AccountId(user), ct);
            return Results.NoContent();
        });

        // The web app asks this before it forwards a screen page or a WebSocket. The bearer secret
        // is the screen proxy secret the AppHost shares; the browser never holds it.
        app.MapPost("/api/internal/screen-target", async (Body<ScreenTargetRequest> request, HttpContext http, ScreenService service, IConfiguration configuration, CancellationToken ct) =>
        {
            if (!IsInternal(http, configuration))
            {
                return Results.Unauthorized();
            }

            var target = await service.ResolveTargetAsync(request.Value.Path, request.Value.Query, ct);
            return target is null
                ? Reply.Json(new { error = "This screen is not available." }, 403)
                : Reply.Ok(new { url = target });
        });
        return app;
    }

    private static bool IsInternal(HttpContext http, IConfiguration configuration)
    {
        var secret = configuration["SCREEN_PROXY_SECRET"] ?? "";
        var expected = Encoding.UTF8.GetBytes($"Bearer {secret}");
        var given = Encoding.UTF8.GetBytes(http.Request.Headers.Authorization.ToString());
        return secret.Length > 0 && CryptographicOperations.FixedTimeEquals(expected, given);
    }

    private static Guid AccountId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static async ValueTask<object?> ClientErrors(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        catch (ClientException e)
        {
            return Reply.Json(new { error = e.Message }, e.StatusCode);
        }
    }
}
