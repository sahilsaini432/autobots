namespace Autobots.Web.Services;

/// <summary>Splits a command line into a program and arguments, and reads environment lines.</summary>
public static class CommandLine
{
    public static bool TrySplit(string? text, out string? program, out IReadOnlyList<string> args, out string? error)
    {
        var input = text ?? "";
        var parts = new List<string>();
        var current = new System.Text.StringBuilder();
        var inToken = false;
        char? quote = null;
        for (var i = 0; i < input.Length; i++)
        {
            var c = input[i];
            if (quote is { } open)
            {
                if (c == open)
                {
                    quote = null;
                }
                else if (c == '\\' && i + 1 < input.Length && IsEscaped(input[i + 1]))
                {
                    current.Append(input[++i]);
                }
                else
                {
                    current.Append(c);
                }

                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                if (inToken)
                {
                    parts.Add(current.ToString());
                    current.Clear();
                    inToken = false;
                }
            }
            else if (c is '\'' or '"')
            {
                quote = c;
                inToken = true;
            }
            else if (c == '\\' && i + 1 < input.Length && IsEscaped(input[i + 1]))
            {
                current.Append(input[++i]);
                inToken = true;
            }
            else
            {
                current.Append(c);
                inToken = true;
            }
        }

        if (quote is not null)
        {
            program = null;
            args = [];
            error = "The command has a quote without an end.";
            return false;
        }

        if (inToken)
        {
            parts.Add(current.ToString());
        }

        program = parts.Count > 0 ? parts[0] : null;
        args = parts.Skip(1).ToList();
        error = null;
        return true;
    }

    public static bool TryReadEnvironment(string? text, out IReadOnlyDictionary<string, string> values, out string? error)
    {
        var result = new Dictionary<string, string>();
        foreach (var raw in (text ?? "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            var index = line.IndexOf('=');
            if (index < 0 || string.IsNullOrWhiteSpace(line[..index]))
            {
                values = result;
                error = "Write each variable as NAME=value.";
                return false;
            }

            result[line[..index].Trim()] = line[(index + 1)..].Trim();
        }

        values = result;
        error = null;
        return true;
    }

    private static bool IsEscaped(char c) => c is ' ' or '\'' or '"' or '\\';
}
