using System.IO.Compression;
using System.Text;
using Autobots.Auth;
using Newtonsoft.Json.Linq;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Autobots.Agent.Skills;

/// <summary>One file of a package. The path uses '/' and is relative to the root of the source.</summary>
public sealed record SkillFile(string Path, byte[] Content);

/// <summary>One file of a typed form, as text.</summary>
public sealed record SkillTextFile(string? Path, string? Content);

/// <summary>One skill of a package: the header fields, the instructions and every file of its folder.</summary>
public sealed record SkillPackage(string Name, string Description, string Instructions, JArray Files)
{
    public const int MaxName = 80;
    public const int MaxDescription = 1024;
    public const int MaxInstructions = 100_000;
    public const int MaxFiles = 200;
    public const int MaxFileBytes = 2_000_000;
    public const int MaxTotalBytes = 5_000_000;
    public const int MaxSkills = 20;
    public const string SkillFileName = "SKILL.md";

    private const int MaxPathLength = 300;

    /// <summary>A strict encoder: it throws on bytes that are not valid UTF-8.</summary>
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>Reads the skills of a zip file. The fallback name for a skill without a name is "skill".</summary>
    public static IReadOnlyList<SkillPackage> ReadZip(Stream zip)
    {
        try
        {
            using var archive = new ZipArchive(zip, ZipArchiveMode.Read);
            var entries = archive.Entries
                .Where(e => !e.FullName.EndsWith('/')
                    && !e.FullName.StartsWith("__MACOSX/", StringComparison.Ordinal)
                    && !(e.FullName.Split('/', '\\').Last() is ".DS_Store" or "Thumbs.db"))
                .ToList();
            if (entries.Count > MaxFiles * MaxSkills)
            {
                throw new InvalidRequestException($"A skill package can have at most {MaxFiles * MaxSkills} files.");
            }

            var files = new List<SkillFile>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var totalBytes = 0L;
            foreach (var entry in entries)
            {
                // The high 16 bits of ExternalAttributes hold the Unix mode. A link has mode 0xA000 set.
                if ((entry.ExternalAttributes >> 16 & 0xF000) == 0xA000)
                {
                    throw new InvalidRequestException("A skill package cannot contain a link.");
                }

                var path = ValidPath(entry.FullName);
                if (!seen.Add(path))
                {
                    throw new InvalidRequestException("Two files of a package have the same path.");
                }

                var content = new MemoryStream();
                using (var source = entry.Open())
                {
                    var buffer = new byte[81_920];
                    while (true)
                    {
                        var read = source.Read(buffer, 0, buffer.Length);
                        if (read == 0)
                        {
                            break;
                        }

                        content.Write(buffer, 0, read);
                        totalBytes += read;
                        if (content.Length > MaxFileBytes || totalBytes > MaxTotalBytes)
                        {
                            throw new InvalidRequestException(content.Length > MaxFileBytes
                                ? $"One file of a package can have at most {MaxFileBytes} bytes."
                                : $"The files of one source can have at most {MaxTotalBytes} bytes.");
                        }
                    }
                }

                files.Add(new SkillFile(path, content.ToArray()));
            }

            return Read(files, "skill");
        }
        catch (InvalidDataException)
        {
            throw new InvalidRequestException("This file is not a zip file.");
        }
    }

    /// <summary>Builds one skill from typed fields. Each file path goes through <see cref="ValidPath"/>.</summary>
    public static SkillPackage FromFields(string? name, string? description, string? instructions, IEnumerable<SkillTextFile>? files)
    {
        var cleanName = name?.Trim() ?? "";
        var cleanDescription = description?.Trim() ?? "";
        var cleanInstructions = instructions?.Trim() ?? "";
        var list = files?.ToList() ?? [];
        Validate(cleanName, cleanDescription, cleanInstructions, list.Count);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        long totalBytes = 0;
        var packageFiles = new JArray();
        foreach (var file in list)
        {
            var path = ValidPath(file.Path ?? throw new InvalidRequestException("A file path of a package is not valid."));
            if (!seen.Add(path))
            {
                throw new InvalidRequestException("Two files of a package have the same path.");
            }

            var content = file.Content ?? "";
            var bytes = StrictUtf8.GetBytes(content);
            if (bytes.Length > MaxFileBytes)
            {
                throw new InvalidRequestException($"One file of a package can have at most {MaxFileBytes} bytes.");
            }

            totalBytes += bytes.Length;
            if (totalBytes > MaxTotalBytes)
            {
                throw new InvalidRequestException($"The files of one source can have at most {MaxTotalBytes} bytes.");
            }

            packageFiles.Add(new JObject { ["path"] = path, ["content"] = content });
        }

        return new SkillPackage(cleanName, cleanDescription, cleanInstructions, packageFiles);
    }

    /// <summary>Finds the skills in the files of one source. Each SKILL.md marks one skill folder.</summary>
    public static IReadOnlyList<SkillPackage> Read(IReadOnlyCollection<SkillFile> files, string fallbackName)
    {
        var clean = new List<SkillFile>(files.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            var path = ValidPath(file.Path);
            if (!seen.Add(path))
            {
                throw new InvalidRequestException("Two files of a package have the same path.");
            }

            clean.Add(new SkillFile(path, file.Content));
        }

        if (clean.Any(f => f.Content.Length > MaxFileBytes))
        {
            throw new InvalidRequestException($"One file of a package can have at most {MaxFileBytes} bytes.");
        }

        if (clean.Sum(f => (long)f.Content.Length) > MaxTotalBytes)
        {
            throw new InvalidRequestException($"The files of one source can have at most {MaxTotalBytes} bytes.");
        }

        // A SKILL.md in the root means one skill and all files belong to it.
        var root = clean.Any(f => f.Path == SkillFileName);
        string[] folders = root
            ? [""]
            : [.. clean.Select(f => FolderOf(f.Path)).Where(f => f is not null && AllowedFolder(f!)).Select(f => f!).Distinct().Order(StringComparer.Ordinal)];
        if (folders.Length == 0)
        {
            throw new InvalidRequestException("There is no SKILL.md file. A skill is a folder with a SKILL.md file in it.");
        }

        if (folders.Length > MaxSkills)
        {
            throw new InvalidRequestException($"One source can have at most {MaxSkills} skills.");
        }

        return [.. folders.Select(folder => Build(folder, clean, fallbackName))];
    }

    /// <summary>Returns the bytes of one entry of <see cref="Files"/>.</summary>
    public static byte[] ContentOf(JObject file)
    {
        var content = (string?)file["content"] ?? "";
        return ((string?)file["encoding"]) == "base64" ? Convert.FromBase64String(content) : StrictUtf8.GetBytes(content);
    }

    /// <summary>Returns the clean path, or throws when the path is not a safe relative file path.</summary>
    public static string ValidPath(string path)
    {
        path = path.Replace('\\', '/');
        if (path.Length == 0 || path.Length > MaxPathLength || path.StartsWith('/'))
        {
            throw new InvalidRequestException("A file path of a package is not valid.");
        }

        foreach (var segment in path.Split('/'))
        {
            if (segment.Length == 0 || segment is "." or ".." || segment.Any(char.IsControl)
                || (segment.Length >= 2 && segment[1] == ':' && char.IsAsciiLetter(segment[0])))
            {
                throw new InvalidRequestException("A file path of a package is not valid.");
            }
        }

        return path;
    }

    /// <summary>Returns the folder of a SKILL.md file, with a trailing '/', or null when the path is not a SKILL.md.</summary>
    private static string? FolderOf(string path) =>
        path.EndsWith("/" + SkillFileName, StringComparison.Ordinal) ? path[..^SkillFileName.Length] : null;

    /// <summary>A skill folder is one top folder, <c>skills/name</c> or <c>top/skills/name</c>.</summary>
    private static bool AllowedFolder(string folder)
    {
        var segments = folder.TrimEnd('/').Split('/');
        return segments.Length switch
        {
            1 => true,
            2 => segments[0] == "skills",
            3 => segments[1] == "skills",
            _ => false,
        };
    }

    private static SkillPackage Build(string folder, IReadOnlyCollection<SkillFile> files, string fallbackName)
    {
        var members = (folder.Length == 0 ? files : files.Where(f => f.Path.StartsWith(folder, StringComparison.Ordinal))).ToList();
        var skillFile = members.First(f => f.Path == folder + SkillFileName);
        var document = TextOf(skillFile);
        var (headerName, headerDescription, body) = SplitHeader(document, folder);

        var folderName = folder.TrimEnd('/').Split('/').Last();
        var name = FirstOf(headerName, folderName, fallbackName);
        var description = headerDescription ?? "";
        var instructions = body.Trim();

        Validate(name, description, instructions, members.Count);

        var skillFiles = new JArray();
        foreach (var file in members.OrderBy(f => f.Path, StringComparer.Ordinal))
        {
            var entry = new JObject { ["path"] = folder.Length == 0 ? file.Path : file.Path[folder.Length..] };
            if (IsText(file.Content, out var text))
            {
                entry["content"] = text;
            }
            else
            {
                entry["content"] = Convert.ToBase64String(file.Content);
                entry["encoding"] = "base64";
            }

            skillFiles.Add(entry);
        }

        return new SkillPackage(name, description, instructions, skillFiles);
    }

    private static string TextOf(SkillFile file)
    {
        try
        {
            return StrictUtf8.GetString(file.Content);
        }
        catch (DecoderFallbackException)
        {
            throw new InvalidRequestException($"The {SkillFileName} file must be text.");
        }
    }

    /// <summary>True when the bytes are valid UTF-8 without a NUL character. Postgres JSON cannot hold a NUL.</summary>
    private static bool IsText(byte[] bytes, out string text)
    {
        try
        {
            text = StrictUtf8.GetString(bytes);
            return !text.Contains('\0');
        }
        catch (DecoderFallbackException)
        {
            text = "";
            return false;
        }
    }

    private static string FirstOf(params string?[] values)
    {
        foreach (var value in values)
        {
            var trimmed = value?.Trim();
            if (!string.IsNullOrEmpty(trimmed))
            {
                return trimmed;
            }
        }

        return "";
    }

    /// <summary>Reads the YAML between the first line --- and the next line ---. A document without a header is allowed.</summary>
    private static (string? Name, string? Description, string Body) SplitHeader(string document, string folder)
    {
        var text = document.TrimStart('\uFEFF').Replace("\r\n", "\n", StringComparison.Ordinal);
        if (!text.StartsWith("---\n", StringComparison.Ordinal))
        {
            return (null, null, text);
        }

        var end = text.IndexOf("\n---", 4, StringComparison.Ordinal);
        if (end < 0)
        {
            return (null, null, text);
        }

        var header = text[4..end];
        var body = text[(end + 4)..];
        if (header.Trim().Length == 0)
        {
            return (null, null, body);
        }

        YamlStream yaml;
        try
        {
            yaml = new YamlStream();
            yaml.Load(new StringReader(header));
        }
        catch (YamlException)
        {
            throw new InvalidRequestException($"The YAML header of {Where(folder)} is not valid.");
        }

        if (yaml.Documents.Count == 0)
        {
            return (null, null, body);
        }

        if (yaml.Documents[0].RootNode is not YamlMappingNode mapping)
        {
            throw new InvalidRequestException($"The YAML header of {Where(folder)} is not a mapping of fields.");
        }

        string? name = null;
        string? description = null;
        foreach (var (key, value) in mapping.Children)
        {
            var field = (key as YamlScalarNode)?.Value;
            if (field is not ("name" or "description"))
            {
                continue;
            }

            if (value is not YamlScalarNode scalar)
            {
                throw new InvalidRequestException($"The {field} field of the YAML header must be text.");
            }

            var scalarText = scalar.Value?.Trim() ?? "";
            if (field == "name")
            {
                name = scalarText;
            }
            else
            {
                description = scalarText;
            }
        }

        return (name, description, body);
    }

    private static string Where(string folder) => folder.Length == 0 ? "the root folder" : $"the {folder.TrimEnd('/')} folder";

    private static void Validate(string name, string description, string instructions, int fileCount)
    {
        if (name.Length == 0 || name.Length > MaxName)
        {
            throw new InvalidRequestException($"A skill needs a name of 1 to {MaxName} characters.");
        }

        if (name.Any(char.IsControl))
        {
            throw new InvalidRequestException("A skill name cannot contain control characters.");
        }

        if (description.Length > MaxDescription)
        {
            throw new InvalidRequestException($"The description can have at most {MaxDescription} characters.");
        }

        if (instructions.Length == 0 || instructions.Length > MaxInstructions)
        {
            throw new InvalidRequestException($"A skill needs instructions of 1 to {MaxInstructions} characters.");
        }

        if (fileCount > MaxFiles)
        {
            throw new InvalidRequestException($"A skill can have at most {MaxFiles} files.");
        }
    }
}
