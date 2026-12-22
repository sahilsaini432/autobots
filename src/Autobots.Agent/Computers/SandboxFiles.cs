using System.Text;
using Autobots.Agent.Tools;

namespace Autobots.Agent.Computers;

/// <summary>One entry of a directory.</summary>
public sealed record SandboxFileEntry(string Name, bool IsDirectory, long Size);

/// <summary>File operations of a computer. All of them use commands that a Linux image has, so they work with any <see cref="ISandboxProvider"/>.</summary>
public static class SandboxFiles
{
    public const int MaxReadBytes = 100_000;
    public const int MaxReadLines = 2000;
    public const int MaxWriteBytes = 256_000;
    private const int ChunkBytes = 48_000;

    // Prints the lines s to s+n-1, at most m bytes, then the number of the last line shown and the number of lines in the file.
    private const string Program =
        "NR >= s && NR < s + n && b < m { l = substr($0, 1, m - b); b += length(l) + 1; print l; last = NR } END { print last; print NR }";

    /// <summary>Reads a range of lines of a text file: the <paramref name="limit"/> lines that start at <paramref name="offset"/>. It tells the model how to read the next range.</summary>
    public static async Task<string> ReadAsync(ISandboxProvider provider, string handle, string path, int offset, int limit, CancellationToken cancellationToken)
    {
        var result = await provider.ExecAsync(handle, ["awk", "-v", $"s={offset}", "-v", $"n={limit}", "-v", $"m={MaxReadBytes}", Program, path], null, cancellationToken);
        if (result.ExitCode != 0)
        {
            throw new ToolInputException(Clean(result.Error, $"Cannot read {path}."));
        }

        // The content comes first. The last two lines are the number of the last line shown and the number of lines in the file.
        var lines = result.Output.TrimEnd('\n').Split('\n');
        var total = int.TryParse(lines[^1], out var count) ? count : 0;
        var shown = int.TryParse(lines[^2], out var shownCount) ? shownCount : 0;
        var content = string.Join('\n', lines[..^2]);
        if (shown == 0 && total > 0)
        {
            return $"[The file has {total} lines. Line {offset} is after the end.]";
        }

        if (shown < total)
        {
            return content + $"\n[Lines {offset}-{shown} of {total}. To read more, call read_file with offset {shown + 1}.]";
        }

        return content;
    }

    /// <summary>Reads a file of any type. A file larger than <paramref name="maxBytes"/> is refused.</summary>
    public static async Task<byte[]> ReadBytesAsync(ISandboxProvider provider, string handle, string path, int maxBytes, CancellationToken cancellationToken)
    {
        var result = await provider.ExecAsync(
            handle,
            ["sh", "-c", "size=$(wc -c < \"$1\") || exit 1; [ \"$size\" -le \"$2\" ] || { echo \"The file has $size bytes. The most is $2.\" >&2; exit 3; }; base64 -w 0 -- \"$1\"", "sh", path, maxBytes.ToString()],
            null,
            cancellationToken);
        if (result.ExitCode != 0)
        {
            throw new ToolInputException(Clean(result.Error, $"Cannot read {path}."));
        }

        try
        {
            return Convert.FromBase64String(result.Output.Trim());
        }
        catch (FormatException)
        {
            throw new ToolInputException($"Cannot read {path}.");
        }
    }

    /// <summary>Writes a text file. It makes the parent folders. It replaces a file that exists.</summary>
    public static async Task WriteAsync(ISandboxProvider provider, string handle, string path, string content, CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        if (bytes.Length > MaxWriteBytes)
        {
            throw new ToolInputException($"The file is too big. The limit is {MaxWriteBytes} bytes.");
        }

        await WriteBytesAsync(provider, handle, path, bytes, cancellationToken);
    }

    /// <summary>Writes bytes to a file. It makes the parent folders. It replaces a file that exists.</summary>
    public static async Task WriteBytesAsync(ISandboxProvider provider, string handle, string path, byte[] content, CancellationToken cancellationToken)
    {
        // The command reads exactly the given number of bytes, so it needs no end of input. A named pipe cannot close one side.
        // A program gets no input, so the text goes in base64 chunks as arguments. The file appears when the last chunk is in.
        const string script = "set -e; f=\"$1.autobots-part\"; if [ \"$3\" = 1 ]; then mkdir -p -- \"$(dirname -- \"$1\")\"; : > \"$f\"; fi; "
            + "printf %s \"$2\" | base64 -d >> \"$f\"; if [ \"$4\" = 1 ]; then mv -f -- \"$f\" \"$1\"; fi";
        var chunks = content.Length == 0 ? 1 : (content.Length + ChunkBytes - 1) / ChunkBytes;
        for (var i = 0; i < chunks; i++)
        {
            var part = Convert.ToBase64String(content, i * ChunkBytes, Math.Min(ChunkBytes, content.Length - (i * ChunkBytes)));
            var result = await provider.ExecAsync(
                handle, ["sh", "-c", script, "sh", path, part, i == 0 ? "1" : "0", i == chunks - 1 ? "1" : "0"], null, cancellationToken);
            if (result.ExitCode != 0)
            {
                throw new ToolInputException(Clean(result.Error, $"Cannot write {path}."));
            }
        }
    }

    /// <summary>Lists one directory. Folders come first.</summary>
    public static async Task<IReadOnlyList<SandboxFileEntry>> ListAsync(ISandboxProvider provider, string handle, string path, CancellationToken cancellationToken)
    {
        var result = await provider.ExecAsync(handle, ["find", path, "-maxdepth", "1", "-mindepth", "1", "-printf", "%y\t%s\t%f\\n"], null, cancellationToken);
        if (result.ExitCode != 0)
        {
            throw new ToolInputException(Clean(result.Error, $"Cannot list {path}."));
        }

        return [.. result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split('\t', 3))
            .Where(parts => parts.Length == 3)
            .Select(parts => new SandboxFileEntry(parts[2], parts[0] == "d", long.TryParse(parts[1], out var size) ? size : 0))
            .OrderByDescending(e => e.IsDirectory).ThenBy(e => e.Name, StringComparer.Ordinal)];
    }

    private static string Clean(string error, string fallback) => string.IsNullOrWhiteSpace(error) ? fallback : error.Trim();
}
