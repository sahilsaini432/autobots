using Markdig;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Autobots.Web.Services;

/// <summary>Turns message text into safe HTML. Raw HTML in the text is escaped, and only safe link targets stay.</summary>
public static class ChatMarkdown
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .UseSoftlineBreakAsHardlineBreak()
        .DisableHtml()
        .Build();

    public static string ToHtml(string text)
    {
        var document = Markdown.Parse(text, Pipeline);
        foreach (var link in document.Descendants<LinkInline>())
        {
            if (!IsSafe(link.Url))
            {
                link.Url = "#";
            }

            if (!link.IsImage)
            {
                var attributes = link.GetAttributes();
                attributes.AddProperty("rel", "noopener noreferrer nofollow");
                attributes.AddProperty("target", "_blank");
            }
        }

        return Markdown.ToHtml(document, Pipeline);
    }

    private static bool IsSafe(string? url) =>
        !string.IsNullOrEmpty(url)
        && (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)
            || url.StartsWith('#'));
}
