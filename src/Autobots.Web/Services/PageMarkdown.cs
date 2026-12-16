using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Autobots.Web.Services;

/// <summary>
/// Turns page Markdown into safe HTML. Raw HTML is escaped. A <c>picture:name</c> image points at the pictures of the
/// page. A fenced <c>chart</c> block stays a code block and a <c>mermaid</c> block becomes a diagram element; the browser
/// draws both (<c>/js/pages.js</c>).
/// </summary>
public static class PageMarkdown
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .DisableHtml()
        .Build();

    /// <param name="picturesBase">The address of the pictures of the page, for example <c>/pages/&lt;id&gt;/pictures/</c>.</param>
    public static string ToHtml(string text, string picturesBase)
    {
        var document = Markdown.Parse(text, Pipeline);
        foreach (var link in document.Descendants<LinkInline>())
        {
            if (link.IsImage && link.Url?.StartsWith("picture:", StringComparison.Ordinal) == true)
            {
                var name = link.Url["picture:".Length..];
                link.Url = name.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-') && name.Length is > 0 and <= 40
                    ? picturesBase + name
                    : "#";
            }
            else if (!IsSafe(link.Url))
            {
                link.Url = "#";
            }
        }

        return Markdown.ToHtml(document, Pipeline);
    }

    /// <summary>The id of the page that a page tool saved, from the text of its result.</summary>
    public static Guid? PageIdOf(string toolName, string result) =>
        toolName is "page_create" or "page_update"
        && result.StartsWith("Saved page ", StringComparison.Ordinal)
        && result.Length >= 47
        && Guid.TryParse(result.AsSpan(11, 36), out var id)
            ? id
            : null;

    private static bool IsSafe(string? url) =>
        !string.IsNullOrEmpty(url)
        && (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)
            || url.StartsWith('#'));
}
