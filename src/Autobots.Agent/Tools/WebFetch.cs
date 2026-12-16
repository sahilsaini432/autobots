using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace Autobots.Agent.Tools;

/// <summary>Options of the web tools. The defaults suit production.</summary>
public sealed class WebToolOptions
{
    /// <summary>The most text that a fetch returns to the model.</summary>
    public int MaxChars { get; set; } = 20000;

    /// <summary>The most bytes that a fetch reads from the network.</summary>
    public int MaxBytes { get; set; } = 2 * 1024 * 1024;

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// When false, a fetch cannot reach loopback, private or link-local addresses. This stops a bot from reading
    /// the internal network of the host. Only tests set it to true.
    /// </summary>
    public bool AllowPrivateNetworks { get; set; }
}

/// <summary>Fetches a public page and returns its text.</summary>
public sealed partial class WebFetchTool : ITool, IDisposable
{
    private readonly WebToolOptions _options;
    private readonly HttpClient _http;

    public WebFetchTool(WebToolOptions options)
    {
        _options = options;
        _http = CreatePublicClient(options, "Autobots/1.0 (+web_fetch)");
    }

    /// <summary>
    /// An HTTP client that reaches only public addresses, unless the options allow private networks. Each connection,
    /// also after a redirect, checks the address that the name resolved to.
    /// </summary>
    public static HttpClient CreatePublicClient(WebToolOptions options, string userAgent, bool followRedirects = true)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = followRedirects,
            MaxAutomaticRedirections = 5,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectCallback = (context, ct) => ConnectAsync(options, context, ct),
        };
        var http = new HttpClient(handler) { Timeout = options.Timeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        return http;
    }

    public ToolDefinition Definition => WebFetchDefinition.Value;

    public bool IsAvailable => true;

    public async Task<ToolOutput> RunAsync(JObject arguments, ToolContext context, CancellationToken cancellationToken)
    {
        var text = (string?)arguments["url"];
        if (!Uri.TryCreate(text, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https"))
        {
            throw new ToolInputException("The url must be a full address that starts with http:// or https://.");
        }

        try
        {
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return $"The page answered with status {(int)response.StatusCode} {response.ReasonPhrase}.";
            }

            var type = response.Content.Headers.ContentType?.MediaType ?? "";
            if (type.Length > 0 && !(type.StartsWith("text/", StringComparison.Ordinal) || type.Contains("json", StringComparison.Ordinal) || type.Contains("xml", StringComparison.Ordinal)))
            {
                return $"The page is a file of type {type}. Only text pages can be read.";
            }

            var body = await ReadLimitedAsync(response, cancellationToken);
            var page = type.Contains("html", StringComparison.Ordinal) ? HtmlToText(body) : body.Trim();
            return page.Length <= _options.MaxChars ? page : page[.._options.MaxChars] + "\n[The text was cut here.]";
        }
        catch (HttpRequestException e)
        {
            return $"The page could not be fetched: {e.InnerException?.Message ?? e.Message}";
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return "The page did not answer in time.";
        }
    }

    public void Dispose() => _http.Dispose();

    private async Task<string> ReadLimitedAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[_options.MaxBytes];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken);
            if (read == 0)
            {
                break;
            }

            length += read;
        }

        return Encoding.UTF8.GetString(buffer, 0, length);
    }

    private static async ValueTask<Stream> ConnectAsync(WebToolOptions options, SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var host = context.DnsEndPoint.Host;
        var addresses = await Dns.GetHostAddressesAsync(host, cancellationToken);
        var allowed = addresses.Where(a => options.AllowPrivateNetworks || IsPublic(a)).ToArray();
        if (allowed.Length == 0)
        {
            throw new HttpRequestException("This address is on a private network. Only public pages can be fetched.");
        }

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(allowed, context.DnsEndPoint.Port, cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>True for an address that is not loopback, private, link-local or otherwise internal.</summary>
    public static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
        {
            return false;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return !(address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast || address.GetAddressBytes()[0] is 0xfc or 0xfd);
        }

        var b = address.GetAddressBytes();
        return !(b[0] is 10 or 0 or >= 224
            || (b[0] == 172 && b[1] is >= 16 and <= 31)
            || (b[0] == 192 && b[1] == 168)
            || (b[0] == 169 && b[1] == 254)
            || (b[0] == 100 && b[1] is >= 64 and <= 127));
    }

    private static string HtmlToText(string html)
    {
        var title = TitleRegex().Match(html) is { Success: true } m ? WebUtility.HtmlDecode(m.Groups[1].Value).Trim() : "";
        var text = DropBlocksRegex().Replace(html, " ");
        text = BreakRegex().Replace(text, "\n");
        text = TagRegex().Replace(text, " ");
        text = WebUtility.HtmlDecode(text);
        text = SpacesRegex().Replace(text, " ");
        text = BlankLinesRegex().Replace(text, "\n\n");
        text = text.Trim();
        return title.Length > 0 ? $"Title: {title}\n\n{text}" : text;
    }

    [GeneratedRegex(@"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex TitleRegex();

    [GeneratedRegex(@"<(script|style|noscript|svg|head)\b.*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex DropBlocksRegex();

    [GeneratedRegex(@"<(br|/p|/div|/li|/h[1-6]|/tr)[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex BreakRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"[ \t\r\f\v]+")]
    private static partial Regex SpacesRegex();

    [GeneratedRegex(@"\s*\n\s*(\n\s*)+")]
    private static partial Regex BlankLinesRegex();
}
