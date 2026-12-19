using System.Net;
using System.Net.Http;
using Yarp.ReverseProxy.Forwarder;

namespace Autobots.Web.Services;

/// <summary>The gateway URL the API resolved for one screen request, for the request transformer.</summary>
public sealed record ScreenTargetFeature(Uri Target);

/// <summary>
/// Rewrites the outgoing request of a screen proxy: the API mapped the browser path to the gateway
/// URL, and the browser path differs from it (the websockify socket carries the VNC token of the
/// target). The browser credentials stay with the web app; the gateway sees none of them.
/// </summary>
public sealed class ScreenHttpTransformer : HttpTransformer
{
    public override async ValueTask TransformRequestAsync(HttpContext httpContext, HttpRequestMessage proxyRequest, string destinationPrefix, CancellationToken cancellationToken)
    {
        await base.TransformRequestAsync(httpContext, proxyRequest, destinationPrefix, cancellationToken);
        if (httpContext.Features.Get<ScreenTargetFeature>() is { } feature)
        {
            proxyRequest.RequestUri = feature.Target;
            proxyRequest.Headers.Host = feature.Target.Authority;
            proxyRequest.Headers.Authorization = null;
            proxyRequest.Headers.Remove("Cookie");
        }
    }
}

/// <summary>
/// Forwards the screen routes to the gateway of a computer. The API checks every path before the
/// web forwards it: an invalid, expired or revoked capability gets a 403, and the browser never
/// sees the gateway URL or the VNC token inside it. A WebSocket keeps the connection until it ends.
/// </summary>
public sealed partial class ScreenProxy(IScreenTargetApi targets, IHttpForwarder forwarder, HttpMessageInvoker client, ILogger<ScreenProxy> logger)
{
    /// <summary>The gateway speaks HTTP/1.1; a WebSocket upgrade needs it too.</summary>
    private static readonly ForwarderRequestConfig ForwarderConfig = new()
    {
        Version = HttpVersion.Version11,
        VersionPolicy = HttpVersionPolicy.RequestVersionExact,
        ActivityTimeout = TimeSpan.FromMinutes(5),
    };

    private static readonly ScreenHttpTransformer Transformer = new();

    public async Task HandleAsync(HttpContext http)
    {
        var path = http.Request.Path.Value ?? "/";
        var query = http.Request.QueryString.HasValue ? http.Request.QueryString.Value![1..] : null;
        var target = await targets.ResolveAsync(path, query, http.RequestAborted);
        if (target is null)
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        if (!Uri.TryCreate(target, UriKind.Absolute, out var targetUri) || targetUri.Scheme is not ("http" or "https"))
        {
            LogBadTarget(logger, target);
            http.Response.StatusCode = StatusCodes.Status502BadGateway;
            return;
        }

        http.Features.Set(new ScreenTargetFeature(targetUri));
        var error = await forwarder.SendAsync(http, targetUri.GetLeftPart(UriPartial.Authority), client, ForwarderConfig, Transformer, http.RequestAborted);
        if (error != ForwarderError.None)
        {
            LogForwardFailed(logger, error);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The API sent a screen target that is not a URL: {Target}")]
    private static partial void LogBadTarget(ILogger logger, string target);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Forwarding a screen request failed: {Error}")]
    private static partial void LogForwardFailed(ILogger logger, ForwarderError error);
}
