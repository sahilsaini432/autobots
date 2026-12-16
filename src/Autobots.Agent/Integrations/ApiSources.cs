using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Autobots.Agent.Tools;
using Autobots.Auth;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Autobots.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;

namespace Autobots.Agent.Integrations;

/// <summary>A tool that calls an API. The model sees it like any other tool, so the same approval rules apply.</summary>
public sealed class ApiTool(ToolDefinition definition, Func<JObject, CancellationToken, Task<ToolOutput>> run) : ITool
{
    public ToolDefinition Definition => definition;

    public bool IsAvailable => true;

    public Task<ToolOutput> RunAsync(JObject arguments, ToolContext context, CancellationToken cancellationToken) => run(arguments, cancellationToken);
}

/// <summary>
/// The tools of the integrations that are an OpenAPI document or a GraphQL endpoint. The tools are built from the document or the
/// schema, and a call uses the headers of the integration. All requests go to public addresses only and follow no redirect,
/// because a header holds a secret.
/// </summary>
public sealed class ApiSources(IServiceScopeFactory scopes, SecretProtector protector, WebToolOptions web) : IDisposable
{
    private static readonly TimeSpan CacheTime = TimeSpan.FromMinutes(10);

    private sealed record Cached(string Stamp, DateTimeOffset At, IReadOnlyList<ApiTool> Tools);

    private readonly Dictionary<Guid, Cached> _cache = [];
    private readonly HttpClient _http = WebFetchTool.CreatePublicClient(web, "Autobots/1.0 (+api)", followRedirects: false);

    public static bool IsApiTransport(string transport) => transport is IntegrationCatalog.OpenApi or IntegrationCatalog.GraphQl;

    /// <summary>Returns the tools of one integration. A source that cannot be read throws, and the caller decides what to show.</summary>
    public async Task<IReadOnlyList<ApiTool>> ToolsAsync(Guid integrationId, string integrationName, CancellationToken ct)
    {
        var (integration, config) = await LoadAsync(integrationId, ct);
        var stamp = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{integration.Transport}|{integration.Url}|{integration.EncryptedConfig}")));
        lock (_cache)
        {
            if (_cache.TryGetValue(integrationId, out var hit) && hit.Stamp == stamp && DateTimeOffset.UtcNow - hit.At < CacheTime)
            {
                return hit.Tools;
            }
        }

        var url = new Uri(integration.Url ?? throw new InvalidRequestException("This integration needs an address."));
        IReadOnlyList<ApiTool> tools = integration.Transport == IntegrationCatalog.OpenApi
            ? await OpenApiSource.BuildAsync(_http, url, config.Headers, integrationName, web, ct)
            : await GraphQlSource.BuildAsync(_http, url, config.Headers, integrationName, web, ct);
        lock (_cache)
        {
            _cache[integrationId] = new Cached(stamp, DateTimeOffset.UtcNow, tools);
        }

        return tools;
    }

    public async Task<McpTestResult> TestAsync(Guid integrationId, string integrationName, CancellationToken ct)
    {
        Forget(integrationId);
        try
        {
            var tools = await ToolsAsync(integrationId, integrationName, ct);
            return new McpTestResult("ok", Tools: [.. tools.Select(t => t.Definition.Name)]);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return new McpTestResult("error", Error: e is ClientException or ToolInputException ? e.Message : "The source did not answer, or its document is not valid.");
        }
    }

    public void Forget(Guid integrationId)
    {
        lock (_cache)
        {
            _cache.Remove(integrationId);
        }
    }

    public void Dispose() => _http.Dispose();

    private async Task<(Integration Integration, McpServerConfig Config)> LoadAsync(Guid id, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var row = await db.Integrations.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, ct) ?? throw new NotFoundException("This integration does not exist.");
        return (row, McpServerConfig.Read(row, protector));
    }

    /// <summary>Sends a request with the headers of the integration and returns the status and the text of the answer, cut to the limit.</summary>
    internal static async Task<string> SendAsync(HttpClient http, HttpRequestMessage request, IReadOnlyDictionary<string, string> headers, WebToolOptions web, CancellationToken ct)
    {
        foreach (var (name, value) in headers)
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        var body = await ReadAsync(response, web.MaxBytes, ct);
        return $"{(int)response.StatusCode}\n{body}";
    }

    /// <summary>Reads at most <paramref name="maxBytes"/> bytes of a body as text.</summary>
    internal static async Task<string> ReadAsync(HttpResponseMessage response, int maxBytes, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[maxBytes];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), ct);
            if (read == 0)
            {
                break;
            }

            length += read;
        }

        return Encoding.UTF8.GetString(buffer, 0, length);
    }

    internal static string Cut(string text, int max) => text.Length <= max ? text : text[..max] + "\n[The text was cut here.]";

    internal static HttpContent Json(JToken body) => new StringContent(body.ToString(Newtonsoft.Json.Formatting.None), Encoding.UTF8, new MediaTypeHeaderValue("application/json"));
}
