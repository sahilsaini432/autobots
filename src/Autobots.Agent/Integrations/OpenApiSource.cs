using System.Text;
using Autobots.Agent.Tools;
using Autobots.Auth;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Autobots.Agent.Integrations;

/// <summary>Turns each operation of an OpenAPI 3 document (JSON) into a tool.</summary>
internal static class OpenApiSource
{
    private const int MaxOperations = 100;
    private const int MaxRefDepth = 6;
    private static readonly string[] Methods = ["get", "post", "put", "patch", "delete"];

    public static async Task<IReadOnlyList<ApiTool>> BuildAsync(
        HttpClient http, Uri spec, IReadOnlyDictionary<string, string> headers, string integrationName, WebToolOptions web, CancellationToken ct)
    {
        string text;
        using (var request = new HttpRequestMessage(HttpMethod.Get, spec))
        {
            request.Headers.TryAddWithoutValidation("Accept", "application/json");
            foreach (var (name, value) in headers)
            {
                request.Headers.TryAddWithoutValidation(name, value);
            }

            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidRequestException($"The OpenAPI document answered with status {(int)response.StatusCode}.");
            }

            text = await ApiSources.ReadAsync(response, web.MaxBytes, ct);
        }

        JObject document;
        try
        {
            document = JObject.Parse(text);
        }
        catch (JsonException)
        {
            throw new InvalidRequestException("The OpenAPI document must be JSON.");
        }

        if (document["paths"] is not JObject paths || document["openapi"] is null)
        {
            throw new InvalidRequestException("This is not an OpenAPI 3 document.");
        }

        var server = ServerOf(document, spec);
        var tools = new List<ApiTool>();
        var used = new HashSet<string>();
        foreach (var (path, item) in paths)
        {
            foreach (var method in Methods)
            {
                if (item?[method] is not JObject operation || tools.Count >= MaxOperations)
                {
                    continue;
                }

                var id = (string?)operation["operationId"] ?? $"{method}_{path}";
                var name = McpTool.NameFor(integrationName, id);
                if (!used.Add(name))
                {
                    continue;
                }

                tools.Add(Tool(http, document, item, operation, method, path, server, headers, web, name));
            }
        }

        return tools;
    }

    /// <summary>The server of the document. A server on another host is ignored, so a secret header never goes to a host that the person did not name.</summary>
    private static string ServerOf(JObject document, Uri spec)
    {
        var origin = spec.GetLeftPart(UriPartial.Authority);
        if ((string?)document["servers"]?[0]?["url"] is not { Length: > 0 } text)
        {
            return origin;
        }

        var server = Uri.TryCreate(text, UriKind.Absolute, out var absolute) ? absolute : new Uri(spec, text);
        return server.Host == spec.Host && server.Scheme == spec.Scheme && server.Port == spec.Port ? server.AbsoluteUri.TrimEnd('/') : origin;
    }

    private static ApiTool Tool(
        HttpClient http, JObject document, JToken pathItem, JObject operation, string method, string path, string server,
        IReadOnlyDictionary<string, string> headers, WebToolOptions web, string name)
    {
        var properties = new JObject();
        var required = new JArray();
        var locations = new Dictionary<string, string>();
        foreach (var parameter in Parameters(document, pathItem, operation))
        {
            var where = (string?)parameter["in"];
            var parameterName = (string?)parameter["name"];
            if (where is not ("path" or "query") || string.IsNullOrEmpty(parameterName))
            {
                continue;
            }

            var schema = Resolve(document, parameter["schema"] as JObject ?? new JObject { ["type"] = "string" }, 0);
            if ((string?)parameter["description"] is { } description)
            {
                schema["description"] = description;
            }

            properties[parameterName] = schema;
            locations[parameterName] = where;
            if (where == "path" || (bool?)parameter["required"] == true)
            {
                required.Add(parameterName);
            }
        }

        var hasBody = false;
        if (operation["requestBody"] is JObject body && Resolve(document, body, 0)["content"]?["application/json"]?["schema"] is JObject bodySchema)
        {
            properties["body"] = Resolve(document, bodySchema, 0);
            hasBody = true;
            if ((bool?)body["required"] == true)
            {
                required.Add("body");
            }
        }

        var description2 = (string?)operation["summary"] ?? (string?)operation["description"] ?? $"{method.ToUpperInvariant()} {path}";
        var definition = new ToolDefinition(
            name,
            ApiSources.Cut($"{description2} ({method.ToUpperInvariant()} {path})", 1000),
            new JObject { ["type"] = "object", ["properties"] = properties, ["required"] = required }.ToString(Formatting.None));
        return new ApiTool(definition, async (arguments, ct) =>
        {
            var url = new StringBuilder(server).Append(Fill(path, arguments, locations));
            var query = locations.Where(l => l.Value == "query" && arguments[l.Key] is { Type: not JTokenType.Null }).SelectMany(l => Values(l.Key, arguments[l.Key]!)).ToList();
            if (query.Count > 0)
            {
                url.Append('?').Append(string.Join('&', query));
            }

            using var request = new HttpRequestMessage(new HttpMethod(method.ToUpperInvariant()), url.ToString());
            if (hasBody && arguments["body"] is { Type: not JTokenType.Null } payload)
            {
                request.Content = ApiSources.Json(payload);
            }

            try
            {
                return ApiSources.Cut(await ApiSources.SendAsync(http, request, headers, web, ct), web.MaxChars);
            }
            catch (HttpRequestException e)
            {
                throw new ToolInputException($"The API could not be reached: {e.InnerException?.Message ?? e.Message}");
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new ToolInputException("The API did not answer in time.");
            }
        });
    }

    private static string Fill(string path, JObject arguments, Dictionary<string, string> locations)
    {
        foreach (var (name, where) in locations.Where(l => l.Value == "path"))
        {
            var value = arguments[name]?.ToString() ?? throw new ToolInputException($"The path value {name} is missing.");
            path = path.Replace("{" + name + "}", Uri.EscapeDataString(value), StringComparison.Ordinal);
        }

        return path;
    }

    private static IEnumerable<string> Values(string name, JToken value) =>
        value is JArray list
            ? list.Select(v => $"{Uri.EscapeDataString(name)}={Uri.EscapeDataString(v.ToString())}")
            : [$"{Uri.EscapeDataString(name)}={Uri.EscapeDataString(value.ToString())}"];

    private static IEnumerable<JObject> Parameters(JObject document, JToken pathItem, JObject operation) =>
        (pathItem["parameters"] as JArray ?? []).Concat(operation["parameters"] as JArray ?? [])
            .OfType<JObject>().Select(p => Resolve(document, p, 0));

    /// <summary>Replaces local <c>$ref</c> values with what they point to, to a depth limit. A reference that is deeper stays as a plain object.</summary>
    private static JObject Resolve(JObject document, JObject node, int depth)
    {
        if ((string?)node["$ref"] is { } reference)
        {
            if (depth >= MaxRefDepth || !reference.StartsWith("#/", StringComparison.Ordinal))
            {
                return new JObject { ["type"] = "object" };
            }

            var target = document.SelectToken(string.Join('.', reference[2..].Split('/').Select(s => $"['{s.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal)}']")));
            return target is JObject found ? Resolve(document, found, depth + 1) : new JObject { ["type"] = "object" };
        }

        var copy = new JObject();
        foreach (var property in node.Properties())
        {
            copy[property.Name] = Walk(document, property.Value, depth);
        }

        return copy;
    }

    private static JToken Walk(JObject document, JToken value, int depth) => value switch
    {
        JObject o => Resolve(document, o, depth),
        JArray a => new JArray(a.Select(v => Walk(document, v, depth))),
        _ => value.DeepClone(),
    };
}
