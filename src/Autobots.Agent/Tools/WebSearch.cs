using System.Text;
using Newtonsoft.Json.Linq;

namespace Autobots.Agent.Tools;

public sealed record SearchHit(string Title, string Url, string Snippet);

/// <summary>A source of web search results. The search tool is off until the host registers a provider.</summary>
public interface IWebSearchProvider
{
    Task<IReadOnlyList<SearchHit>> SearchAsync(string query, int limit, CancellationToken cancellationToken);
}

/// <summary>Searches with a SearXNG server. The host registers it when <c>Search:SearxngUrl</c> is set.</summary>
public sealed class SearxngSearchProvider(HttpClient http, Uri baseUrl) : IWebSearchProvider
{
    public async Task<IReadOnlyList<SearchHit>> SearchAsync(string query, int limit, CancellationToken cancellationToken)
    {
        var url = new Uri(baseUrl, $"search?format=json&q={Uri.EscapeDataString(query)}");
        var results = JObject.Parse(await http.GetStringAsync(url, cancellationToken))["results"] as JArray ?? [];
        return [.. results.OfType<JObject>().Take(limit).Select(r => new SearchHit(
            (string?)r["title"] ?? "", (string?)r["url"] ?? "", (string?)r["content"] ?? ""))];
    }
}

/// <summary>Searches the web with the registered provider.</summary>
public sealed class WebSearchTool(IWebSearchProvider? provider = null) : ITool
{
    public const int Limit = 5;

    public ToolDefinition Definition => WebSearchDefinition.Value;

    public bool IsAvailable => provider is not null;

    public async Task<ToolOutput> RunAsync(JObject arguments, ToolContext context, CancellationToken cancellationToken)
    {
        var query = ((string?)arguments["query"])?.Trim();
        if (string.IsNullOrEmpty(query))
        {
            throw new ToolInputException("The query is empty.");
        }

        var hits = await provider!.SearchAsync(query, Limit, cancellationToken);
        if (hits.Count == 0)
        {
            return "No results.";
        }

        var text = new StringBuilder();
        foreach (var (hit, index) in hits.Select((h, i) => (h, i + 1)))
        {
            text.Append(index).Append(". ").AppendLine(hit.Title).AppendLine(hit.Url).AppendLine(hit.Snippet).AppendLine();
        }

        return text.ToString().Trim();
    }
}
