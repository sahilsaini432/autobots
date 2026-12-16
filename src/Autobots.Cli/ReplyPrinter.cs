using Newtonsoft.Json.Linq;

namespace Autobots.Cli;

/// <summary>
/// Turns the bot messages after the message of the person into terminal output. Each call gives only what is new since
/// the last call: more text of a reply, or a line for each tool call.
/// </summary>
public sealed class ReplyPrinter
{
    private readonly Dictionary<string, int> _printed = [];
    private readonly HashSet<string> _calls = [];

    public (string Text, IReadOnlyList<string> Notes) Next(JArray messages)
    {
        var text = new System.Text.StringBuilder();
        var notes = new List<string>();
        foreach (var message in messages.OfType<JObject>().Where(m => (string?)m["role"] == "bot").OrderBy(m => (int?)m["seq"]))
        {
            var id = (string?)message["id"] ?? "";
            var blocks = message["blocks"] as JArray ?? [];
            var reply = string.Concat(blocks.OfType<JObject>().Where(b => (string?)b["type"] == "text").Select(b => (string?)b["text"]));
            var done = _printed.GetValueOrDefault(id);
            if (reply.Length > done)
            {
                // A new message starts on its own line.
                if (done == 0 && _printed.Count > 0)
                {
                    text.Append('\n');
                }

                text.Append(reply, done, reply.Length - done);
                _printed[id] = reply.Length;
            }

            foreach (var call in blocks.OfType<JObject>().Where(b => (string?)b["type"] == "tool_call"))
            {
                if (_calls.Add((string?)call["callId"] ?? ""))
                {
                    notes.Add($"[{(string?)call["name"]}]");
                }
            }
        }

        return (text.ToString(), notes);
    }
}
