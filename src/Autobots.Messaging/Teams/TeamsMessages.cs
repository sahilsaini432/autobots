using Microsoft.Teams.Apps;
using Microsoft.Teams.Apps.Schema;
using Microsoft.Teams.Apps.Schema.Entities;

namespace Autobots.Messaging.Teams;

/// <summary>Turns a Teams message into the core message, or null when the message is not for the bot.</summary>
public static class TeamsMessages
{
    public static InboundMessage? ToInbound(MessageActivity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        if (string.IsNullOrWhiteSpace(activity.Id) || activity.Conversation is null
            || string.IsNullOrWhiteSpace(activity.Conversation.Id) || activity.From is null)
        {
            return null;
        }

        var senderId = activity.From.Id;
        if (string.IsNullOrWhiteSpace(senderId) || senderId.StartsWith("28:", StringComparison.Ordinal))
        {
            return null;
        }

        var recipientId = activity.Recipient?.Id;
        if (!string.IsNullOrWhiteSpace(recipientId) && string.Equals(senderId, recipientId, StringComparison.Ordinal))
        {
            return null;
        }

        var mentions = activity.GetMentions().ToList();
        var direct = activity.Conversation.ConversationType == ConversationType.Personal;
        if (!direct && !mentions.Any(m => !string.IsNullOrWhiteSpace(recipientId) && string.Equals(m.Mentioned?.Id, recipientId, StringComparison.Ordinal)))
        {
            return null;
        }

        var text = activity.Text ?? "";
        foreach (var mention in mentions)
        {
            if (string.IsNullOrEmpty(mention.Text))
            {
                continue;
            }

            if (string.Equals(mention.Mentioned?.Id, recipientId, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(recipientId))
            {
                text = text.Replace(mention.Text, "", StringComparison.Ordinal);
            }
            else if (mention.Text.StartsWith("<at>", StringComparison.Ordinal) && mention.Text.EndsWith("</at>", StringComparison.Ordinal) && mention.Text.Length > 9)
            {
                text = text.Replace(mention.Text, mention.Text[4..^5].Trim(), StringComparison.Ordinal);
            }
        }

        return new InboundMessage(
            activity.Id,
            activity.Conversation.Id,
            string.IsNullOrWhiteSpace(activity.From.Name) ? "Someone" : activity.From.Name,
            text.Trim(),
            direct,
            [],
            activity.ServiceUrl?.AbsoluteUri);
    }
}
