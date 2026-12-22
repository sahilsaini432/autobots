using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Autobots.Web.Services;

/// <summary>Text for the approval card of an install tool. The card shows the full source. Razor escapes each line.</summary>
public static class ApprovalCard
{
    private static readonly string[] SkillSources = ["library_name", "github", "chat_file", "computer_folder"];
    private static readonly string[] ServerSources = ["library_name", "catalog_id", "url", "command"];
    private static readonly string[] ServerKeys = ["name", "library_name", "catalog_id", "url", "command", "args", "headers", "env"];

    /// <summary>The heading of an install tool that waits for approval. Null for other tools.</summary>
    public static string? Title(string callName) => callName switch
    {
        "install_skill" => "The bot asks to install a skill.",
        "install_mcp_server" => "The bot asks to add an MCP server.",
        _ => null,
    };

    /// <summary>One line per fact of the call. An unknown or a missing argument gives the raw arguments.</summary>
    public static IReadOnlyList<string> Lines(string callName, string argumentsJson)
    {
        if (Title(callName) is null || string.IsNullOrWhiteSpace(argumentsJson))
        {
            return [];
        }

        JObject arguments;
        try
        {
            arguments = JObject.Parse(argumentsJson);
        }
        catch (JsonException)
        {
            return [argumentsJson];
        }

        return callName == "install_skill" ? SkillLines(arguments, argumentsJson) : ServerLines(arguments, argumentsJson);
    }

    private static List<string> SkillLines(JObject arguments, string raw)
    {
        var sources = new List<string>();
        foreach (var property in arguments.Properties())
        {
            if (!SkillSources.Contains(property.Name, StringComparer.Ordinal))
            {
                return [raw];
            }

            var value = StringOrNull(property.Value);
            if (value is null && property.Value.Type is not JTokenType.Null)
            {
                return [raw];
            }

            if (value is { Length: > 0 })
            {
                sources.Add(value);
            }
        }

        return sources.Count == 1 ? sources : [raw];
    }

    private static List<string> ServerLines(JObject arguments, string raw)
    {
        var sources = new List<string>();
        foreach (var property in arguments.Properties())
        {
            if (!ServerKeys.Contains(property.Name, StringComparer.Ordinal))
            {
                return [raw];
            }

            if (ServerSources.Contains(property.Name, StringComparer.Ordinal))
            {
                var value = StringOrNull(property.Value);
                if (value is null && property.Value.Type is not JTokenType.Null)
                {
                    return [raw];
                }

                if (value is { Length: > 0 })
                {
                    sources.Add(value);
                }
            }
        }

        if (sources.Count != 1)
        {
            return [raw];
        }

        var name = TextOf(arguments["name"]);
        if (arguments.TryGetValue("name", out var nameToken) && nameToken.Type is not JTokenType.Null && name is null)
        {
            return [raw];
        }

        var args = ArgsOf(arguments["args"]);
        if (arguments.TryGetValue("args", out var argsToken) && argsToken.Type is not JTokenType.Null && args is null)
        {
            return [raw];
        }

        var headerSecrets = SecretsOf(arguments["headers"], header: true);
        var envSecrets = SecretsOf(arguments["env"], header: false);
        if (headerSecrets is null || envSecrets is null)
        {
            return [raw];
        }

        var secrets = new List<string>(headerSecrets);
        foreach (var secret in envSecrets)
        {
            if (!secrets.Contains(secret, StringComparer.Ordinal))
            {
                secrets.Add(secret);
            }
        }

        var lines = new List<string>();
        if (name is { Length: > 0 })
        {
            lines.Add(name);
        }

        lines.Add(SourceLine(arguments));
        if (secrets.Count > 0)
        {
            lines.Add("Secrets: " + string.Join(", ", secrets));
        }

        return lines;
    }

    private static string SourceLine(JObject arguments)
    {
        var url = TextOf(arguments["url"]);
        if (url is { Length: > 0 })
        {
            return url;
        }

        var command = TextOf(arguments["command"]);
        if (command is { Length: > 0 })
        {
            var parts = new List<string> { Quote(command) };
            foreach (var arg in ArgsOf(arguments["args"]) ?? [])
            {
                parts.Add(Quote(arg));
            }

            return string.Join(' ', parts);
        }

        return TextOf(arguments["library_name"]) ?? TextOf(arguments["catalog_id"]) ?? "";
    }

    /// <summary>Secret names from a headers or an env object. The values are secret names, never values. Null for a bad shape.</summary>
    private static List<string>? SecretsOf(JToken? token, bool header)
    {
        if (token is null || token.Type == JTokenType.Null)
        {
            return [];
        }

        if (token is not JObject obj)
        {
            return null;
        }

        var names = new List<string>();
        foreach (var property in obj.Properties())
        {
            var value = StringOrNull(property.Value);
            if (value is not { Length: > 0 })
            {
                return null;
            }

            var parts = header ? value.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries) : [value.Trim()];
            if (parts.Length == 0)
            {
                return null;
            }

            var name = parts[^1];
            if (name.Length == 0)
            {
                return null;
            }

            if (!names.Contains(name, StringComparer.Ordinal))
            {
                names.Add(name);
            }
        }

        return names;
    }

    private static List<string>? ArgsOf(JToken? token)
    {
        if (token is null || token.Type == JTokenType.Null)
        {
            return [];
        }

        if (token is not JArray array)
        {
            return null;
        }

        var args = new List<string>();
        foreach (var item in array)
        {
            var value = StringOrNull(item);
            if (value is null)
            {
                return null;
            }

            args.Add(value);
        }

        return args;
    }

    private static string? TextOf(JToken? token) => StringOrNull(token);

    private static string? StringOrNull(JToken? token) => token is JValue { Type: JTokenType.String } value ? value.Value as string : null;

    private static string Quote(string value) =>
        value.Length == 0 || value.Contains(' ') || value.Contains('\t') ? $"\"{value}\"" : value;
}
