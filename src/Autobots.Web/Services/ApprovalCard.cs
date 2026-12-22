using System.Globalization;
using System.Text;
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

        List<string> lines;
        try
        {
            var arguments = JObject.Parse(argumentsJson);
            lines = callName == "install_skill" ? SkillLines(arguments, argumentsJson) : ServerLines(arguments, argumentsJson);
        }
        catch (JsonException)
        {
            lines = [argumentsJson];
        }

        return [.. lines.Select(Visible)];
    }

    private static List<string> SkillLines(JObject arguments, string raw)
    {
        string? source = null;
        string label = "";
        foreach (var property in arguments.Properties())
        {
            if (!SkillSources.Contains(property.Name, StringComparer.Ordinal) || !TryString(property.Value, out var value))
            {
                return [raw];
            }

            if (value is { Length: > 0 })
            {
                if (source is not null)
                {
                    return [raw];
                }

                source = value;
                label = SkillLabel(property.Name);
            }
        }

        return source is null ? [raw] : [$"{label} {source}"];
    }

    private static string SkillLabel(string source) => source switch
    {
        "library_name" => "Library:",
        "github" => "GitHub:",
        "chat_file" => "File in this chat:",
        "computer_folder" => "Folder on the computer:",
        _ => "",
    };

    private static List<string> ServerLines(JObject arguments, string raw)
    {
        string? source = null;
        string? sourceValue = null;
        foreach (var property in arguments.Properties())
        {
            if (!ServerKeys.Contains(property.Name, StringComparer.Ordinal))
            {
                return [raw];
            }

            if (!ServerSources.Contains(property.Name, StringComparer.Ordinal))
            {
                continue;
            }

            if (!TryString(property.Value, out var value))
            {
                return [raw];
            }

            if (value is { Length: > 0 })
            {
                if (sourceValue is not null)
                {
                    return [raw];
                }

                source = property.Name;
                sourceValue = value;
            }
        }

        if (source is null || sourceValue is null)
        {
            return [raw];
        }

        if (!TryString(arguments["name"], out var name))
        {
            return [raw];
        }

        var args = ArgsOf(arguments["args"]);
        if (args is null)
        {
            return [raw];
        }

        var headerLines = SecretLinesOf(arguments["headers"], header: true);
        var envLines = SecretLinesOf(arguments["env"], header: false);
        if (headerLines is null || envLines is null)
        {
            return [raw];
        }

        if (source is "library_name" && (args.Count > 0 || headerLines.Count > 0 || envLines.Count > 0)
            || source is "url" && (args.Count > 0 || envLines.Count > 0)
            || source is "command" && headerLines.Count > 0)
        {
            return [raw];
        }

        var lines = new List<string>();
        if (name is { Length: > 0 })
        {
            lines.Add($"Name: {name}");
        }

        lines.Add(SourceLine(source, sourceValue, args));
        lines.AddRange(headerLines);
        lines.AddRange(envLines);
        return lines;
    }

    private static string SourceLine(string source, string value, List<string> args)
    {
        var parts = new List<string> { source == "command" ? Quote(value) : value };
        foreach (var arg in args)
        {
            parts.Add(Quote(arg));
        }

        var label = source switch
        {
            "library_name" => "Library:",
            "catalog_id" => "Catalog:",
            "url" => "Address:",
            _ => "Command:",
        };
        return $"{label} {string.Join(' ', parts)}";
    }

    /// <summary>One line per entry in a headers or an env object. Null for a bad shape.</summary>
    private static List<string>? SecretLinesOf(JToken? token, bool header)
    {
        if (token is null || token.Type == JTokenType.Null)
        {
            return [];
        }

        if (token is not JObject obj)
        {
            return null;
        }

        var lines = new List<string>();
        foreach (var property in obj.Properties())
        {
            if (!TryString(property.Value, out var value) || string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            lines.Add(header ? $"Header {property.Name}: {value}" : $"Variable {property.Name}: secret {value}");
        }

        return lines;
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
            if (!TryString(item, out var value) || value is null)
            {
                return null;
            }

            args.Add(value);
        }

        return args;
    }

    private static bool TryString(JToken? token, out string? value)
    {
        if (token is null || token.Type == JTokenType.Null)
        {
            value = null;
            return true;
        }

        if (token is JValue { Type: JTokenType.String } jValue)
        {
            value = jValue.Value as string;
            return true;
        }

        value = null;
        return false;
    }

    private static string Quote(string value) =>
        value.Length == 0 || value.Any(char.IsWhiteSpace) || value.Contains('"') || value.Contains('\\')
            ? JsonConvert.ToString(value)
            : value;

    private static string Visible(string line)
    {
        StringBuilder? builder = null;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (CharUnicodeInfo.GetUnicodeCategory(ch) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                builder ??= new StringBuilder(line, 0, i, line.Length + 6);
                builder.Append("\\u").Append(((int)ch).ToString("X4", CultureInfo.InvariantCulture));
            }
            else
            {
                builder?.Append(ch);
            }
        }

        return builder?.ToString() ?? line;
    }
}
