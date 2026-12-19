using System.Text;
using Autobots.Agent.Tools;
using Autobots.Auth;
using Newtonsoft.Json.Linq;

namespace Autobots.Agent.Integrations;

/// <summary>Turns a GraphQL endpoint into a <c>query</c> tool and, when the schema has mutations, a <c>mutation</c> tool.</summary>
internal static class GraphQlSource
{
    private const int MaxSchemaChars = 12000;

    private const string Introspection = """
        query { __schema { queryType { name } mutationType { name } types { kind name fields { name args { name type { ...T } } type { ...T } } inputFields { name type { ...T } } } } }
        fragment T on __Type { kind name ofType { kind name ofType { kind name ofType { kind name } } } }
        """;

    public static async Task<IReadOnlyList<ApiTool>> BuildAsync(
        HttpClient http, Uri endpoint, IReadOnlyDictionary<string, string> headers, string integrationName, WebToolOptions web, CancellationToken ct)
    {
        var answer = await PostAsync(http, endpoint, headers, web, Introspection, null, ct);
        if (JObject.Parse(answer)["data"]?["__schema"] is not JObject schema)
        {
            throw new InvalidRequestException("The endpoint did not answer the schema query.");
        }

        var summary = Summarize(schema);
        var tools = new List<ApiTool>
        {
            Tool(http, endpoint, headers, web, McpTool.NameFor(integrationName, "query"), GraphQlDefinitions.Query(summary)),
        };
        if (schema["mutationType"]?["name"] is not null)
        {
            tools.Add(Tool(http, endpoint, headers, web, McpTool.NameFor(integrationName, "mutation"), GraphQlDefinitions.Mutation(summary)));
        }

        return tools;
    }

    private static ApiTool Tool(HttpClient http, Uri endpoint, IReadOnlyDictionary<string, string> headers, WebToolOptions web, string name, string description) =>
        new(new ToolDefinition(name, description, GraphQlDefinitions.ArgumentsSchema), async (arguments, ct) =>
        {
            var query = (string?)arguments["query"];
            if (string.IsNullOrWhiteSpace(query))
            {
                throw new ToolInputException("The query is missing.");
            }

            try
            {
                return ApiSources.Cut(await PostAsync(http, endpoint, headers, web, query, arguments["variables"] as JObject, ct), web.MaxChars);
            }
            catch (HttpRequestException e)
            {
                throw new ToolInputException($"The endpoint could not be reached: {e.InnerException?.Message ?? e.Message}");
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new ToolInputException("The endpoint did not answer in time.");
            }
        });

    private static async Task<string> PostAsync(
        HttpClient http, Uri endpoint, IReadOnlyDictionary<string, string> headers, WebToolOptions web, string query, JObject? variables, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = ApiSources.Json(new JObject { ["query"] = query, ["variables"] = variables }),
        };
        var answer = await ApiSources.SendAsync(http, request, headers, web, ct);
        var split = answer.IndexOf('\n', StringComparison.Ordinal);
        return answer[(split + 1)..];
    }

    /// <summary>A short text of the root fields and of the object and input types, in a form like the schema language.</summary>
    private static string Summarize(JObject schema)
    {
        var roots = new[] { (string?)schema["queryType"]?["name"], (string?)schema["mutationType"]?["name"] };
        var text = new StringBuilder();
        var types = schema["types"] as JArray ?? [];
        foreach (var type in types.OfType<JObject>().Where(t => (string?)t["name"] is { } n && !n.StartsWith("__", StringComparison.Ordinal)
            && (string?)t["kind"] is "OBJECT" or "INPUT_OBJECT")
            .OrderBy(t => roots.Contains((string?)t["name"]) ? 0 : 1))
        {
            var input = (string?)type["kind"] == "INPUT_OBJECT";
            text.Append(input ? "input " : "type ").Append((string?)type["name"]).Append(" { ");
            var fields = (input ? type["inputFields"] : type["fields"]) as JArray ?? [];
            foreach (var field in fields.OfType<JObject>())
            {
                text.Append((string?)field["name"]);
                var args = field["args"] as JArray;
                if (args is { Count: > 0 })
                {
                    text.Append('(').Append(string.Join(", ", args.OfType<JObject>().Select(a => $"{(string?)a["name"]}: {TypeName(a["type"])}"))).Append(')');
                }

                text.Append(": ").Append(TypeName(field["type"])).Append("; ");
            }

            text.AppendLine("}");
            if (text.Length > MaxSchemaChars)
            {
                text.Length = MaxSchemaChars;
                text.AppendLine("\n[The schema was cut here.]");
                break;
            }
        }

        return text.ToString();
    }

    private static string TypeName(JToken? type) => (string?)type?["kind"] switch
    {
        "NON_NULL" => TypeName(type!["ofType"]) + "!",
        "LIST" => "[" + TypeName(type!["ofType"]) + "]",
        _ => (string?)type?["name"] ?? "?",
    };
}
