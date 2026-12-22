using System.Globalization;
using System.Text;
using Autobots.Agent.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Autobots.Agent.Tools;

/// <summary>Finds skills and servers by name. The tool reads only and never installs.</summary>
public sealed class FindExtensionsTool : ITool
{
    public ToolDefinition Definition => FindExtensionsDefinition.Value;

    public bool IsAvailable => true;

    public async Task<ToolOutput> RunAsync(JObject arguments, ToolContext context, CancellationToken cancellationToken)
    {
        var kind = ((string?)arguments["kind"])?.Trim().ToLowerInvariant();
        if (kind is not ("skill" or "server"))
        {
            throw new ToolInputException("The kind must be skill or server.");
        }

        var query = ((string?)arguments["query"])?.Trim() ?? "";
        if (query.Length is < 2 or > 100)
        {
            throw new ToolInputException("The query must have 2 to 100 characters.");
        }

        var finder = context.Services.GetRequiredService<ExtensionFinder>();
        var found = await finder.FindAsync(context.SpaceId, context.BotId, kind, query, cancellationToken);
        return Format(found);
    }

    private static string Format(ExtensionFindResult found)
    {
        if (found.Results.Count == 0 && found.FailedSources.Count == 0)
        {
            return "No results match.";
        }

        var text = new StringBuilder();
        var index = 0;
        foreach (var result in found.Results)
        {
            index++;
            if (index > 1)
            {
                text.AppendLine();
            }

            text.Append(index).Append(". ").AppendLine(Clean(result.Name));
            if (result.Description.Length > 0)
            {
                text.Append("   ").AppendLine(Clean(result.Description));
            }

            text.Append("   Source: ").AppendLine(Clean(result.Source));
            if (result.HasIt)
            {
                text.AppendLine("   This bot has it already.");
            }
            else if (result.InstallTool.Length > 0)
            {
                text.Append("   Install: ").Append(Clean(result.InstallTool)).Append(' ')
                    .AppendLine(Clean(result.InstallArguments.ToString(Formatting.None)));
            }
            else if (result.Source == "library")
            {
                text.AppendLine("   Already in the space.");
            }

            if (result.RequiredHeaders is { Count: > 0 } headers)
            {
                text.Append("   Required headers: ").AppendLine(Clean(string.Join(", ", headers)));
            }

            if (result.RequiredVariables is { Count: > 0 } variables)
            {
                text.Append("   Required environment variables: ").AppendLine(Clean(string.Join(", ", variables)));
            }

            if (result.Stars is { } stars)
            {
                text.Append("   Stars: ").AppendLine(stars.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        foreach (var source in found.FailedSources)
        {
            text.AppendLine();
            text.AppendLine(Clean(source) + " did not answer.");
        }

        return text.ToString().Trim();
    }

    private static string Clean(string text)
    {
        var builder = new StringBuilder(text.Length);
        var space = false;
        foreach (var c in text)
        {
            if (char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format)
            {
                if (!space && builder.Length > 0)
                {
                    builder.Append(' ');
                    space = true;
                }

                continue;
            }

            if (c == ' ')
            {
                if (!space && builder.Length > 0)
                {
                    builder.Append(' ');
                    space = true;
                }

                continue;
            }

            builder.Append(c);
            space = false;
        }

        return builder.ToString().Trim();
    }
}
