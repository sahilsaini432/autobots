namespace Autobots.Messaging;

public static class TextChunks
{
    /// <summary>Splits text into pieces of at most <paramref name="limit"/> characters. It cuts at a line break or a space when it can.</summary>
    public static IReadOnlyList<string> Split(string text, int limit)
    {
        var chunks = new List<string>();
        var rest = text.Trim();
        while (rest.Length > limit)
        {
            var cut = rest.LastIndexOf('\n', limit);
            if (cut < limit / 2)
            {
                cut = rest.LastIndexOf(' ', limit);
            }

            if (cut < limit / 2)
            {
                cut = limit;
            }

            chunks.Add(rest[..cut].TrimEnd());
            rest = rest[cut..].TrimStart();
        }

        if (rest.Length > 0)
        {
            chunks.Add(rest);
        }

        return chunks;
    }
}
