using System.Text;

namespace Autobots.Web.Services;

/// <summary>Writes a chat as a Markdown file.</summary>
public static class ChatMarkdownExport
{
    public static string Build(string title, string botName, IReadOnlyList<MessageInfo> messages)
    {
        var text = new StringBuilder().Append("# ").AppendLine(OneLine(title)).AppendLine();
        foreach (var message in messages.Where(m => m.Role != "system"))
        {
            text.Append("## ").Append(message.Role == "user" ? "You" : OneLine(botName))
                .Append(" · ").AppendLine(message.CreatedAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", System.Globalization.CultureInfo.InvariantCulture)).AppendLine();
            foreach (var block in message.Blocks)
            {
                switch (block.Type)
                {
                    case "text" when block.Text.Length > 0:
                        text.AppendLine(block.Text.TrimEnd()).AppendLine();
                        break;
                    case "attachment":
                        text.Append("Attachment: ").AppendLine(OneLine(block.FileName)).AppendLine();
                        break;
                    case "tool_call":
                        text.Append("> Tool: `").Append(OneLine(block.CallName)).Append("` (").Append(block.CallStatus).AppendLine(")").AppendLine();
                        break;
                    default:
                        break;
                }
            }
        }

        return text.ToString();
    }

    /// <summary>A file name from a chat name: letters, digits, dash and underscore only.</summary>
    public static string FileName(string title)
    {
        var name = new string([.. title.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '-')]).Trim('-');
        while (name.Contains("--", StringComparison.Ordinal))
        {
            name = name.Replace("--", "-", StringComparison.Ordinal);
        }

        return (name.Length == 0 ? "chat" : name[..Math.Min(name.Length, 60)]) + ".md";
    }

    private static string OneLine(string text) => text.ReplaceLineEndings(" ").Trim();
}
