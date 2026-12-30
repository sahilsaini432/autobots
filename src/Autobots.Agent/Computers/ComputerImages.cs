namespace Autobots.Agent.Computers;

/// <summary>An image that a new computer can use.</summary>
/// <param name="Reference">The full reference, for example <c>ghcr.io/example/computer-basic:latest</c>.</param>
/// <param name="Name">The name that a person sees. It comes from the reference, for example <c>computer-basic</c>.</param>
public sealed record ComputerImage(string Reference, string Name);

public static class ComputerImages
{
    /// <summary>Reads the setting <c>Sandbox:Image</c>: one or more references with commas between them. The first is the default.</summary>
    public static IReadOnlyList<string> Parse(string? setting) =>
        [.. (setting ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct()];

    /// <summary>Names each image after the last part of its reference. Images with the same name also show their tag.</summary>
    public static IReadOnlyList<ComputerImage> Named(IReadOnlyList<string> references)
    {
        var repeated = references.GroupBy(ShortName).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        return [.. references.Select(r => new ComputerImage(r, repeated.Contains(ShortName(r)) ? LastPart(r) : ShortName(r)))];
    }

    private static string LastPart(string reference) => reference[(reference.LastIndexOf('/') + 1)..];

    private static string ShortName(string reference) => LastPart(reference).Split('@', ':')[0];
}
