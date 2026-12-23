using System.IO.Compression;

namespace Autobots.Cli;

/// <summary>Lists skills and adds skills from a folder, a zip file, or a GitHub repository.</summary>
public static class SkillsCommand
{
    private const int MaxFiles = 200;
    private const long MaxTotalBytes = 5_000_000;
    private const string SkillFileName = "SKILL.md";

    public static async Task<int> RunAsync(AutobotsApi api, string? spaceName, TextWriter output, CancellationToken cancellationToken)
    {
        foreach (var space in (await api.SpacesAsync(cancellationToken)).Where(s => spaceName is null || string.Equals(s.Name, spaceName, StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var skill in await api.SkillsAsync(space.Id, cancellationToken))
            {
                await output.WriteLineAsync(string.IsNullOrWhiteSpace(skill.Description)
                    ? $"{space.Name} / {skill.Name}"
                    : $"{space.Name} / {skill.Name} - {skill.Description}");
            }
        }

        return 0;
    }

    public static async Task<int> RunAsync(AutobotsApi api, string source, string? botName, string? spaceName, TextWriter output, TextWriter errors, CancellationToken cancellationToken)
    {
        byte[]? zip = null;
        if (Directory.Exists(source))
        {
            zip = BuildZip(source);
        }
        else if (File.Exists(source))
        {
            zip = await File.ReadAllBytesAsync(source, cancellationToken);
        }
        else if (source.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            throw new CliException($"The file does not exist: {source}");
        }

        Guid spaceId;
        Guid? botId = null;
        if (botName is not null)
        {
            (spaceId, var bot) = await AutobotsApi.FindBotAsync(api, botName, spaceName, cancellationToken);
            botId = bot;
        }
        else
        {
            spaceId = (await AutobotsApi.ResolveSpaceAsync(api, spaceName, cancellationToken)).Id;
        }

        var result = zip is not null
            ? await api.UploadSkillPackageAsync(spaceId, botId, new MemoryStream(zip), cancellationToken)
            : await api.ImportSkillsFromGitHubAsync(spaceId, botId, source, cancellationToken);
        foreach (var added in result.Added)
        {
            await output.WriteLineAsync(added);
        }

        foreach (var skipped in result.Skipped)
        {
            await errors.WriteLineAsync(skipped);
        }

        return result.Added.Count > 0 ? 0 : 1;
    }

    private static byte[] BuildZip(string root)
    {
        var files = new List<(string FullPath, string Relative)>();
        CollectFiles(root, "", files);
        files.Sort((a, b) => string.Compare(a.Relative, b.Relative, StringComparison.Ordinal));
        if (files.Count > MaxFiles)
        {
            throw new CliException($"A folder can have at most {MaxFiles} files.");
        }

        var totalBytes = files.Sum(f => new FileInfo(f.FullPath).Length);
        if (totalBytes > MaxTotalBytes)
        {
            throw new CliException($"The files of a folder can have at most {MaxTotalBytes} bytes.");
        }

        if (!files.Any(f => IsSkillLocation(f.Relative)))
        {
            throw new CliException("There is no SKILL.md file. A skill is a folder with a SKILL.md file in it.");
        }

        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            foreach (var (fullPath, relative) in files)
            {
                var entry = archive.CreateEntry(relative);
                using var entryStream = entry.Open();
                using var source = File.OpenRead(fullPath);
                source.CopyTo(entryStream);
            }
        }

        return stream.ToArray();
    }

    private static void CollectFiles(string directory, string prefix, List<(string FullPath, string Relative)> files)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory).OrderBy(e => e, StringComparer.Ordinal))
        {
            var relative = prefix.Length == 0 ? Path.GetFileName(entry) : prefix + "/" + Path.GetFileName(entry);
            if (Path.GetFileName(entry) == ".git" || (File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0)
            {
                continue;
            }

            if (Directory.Exists(entry))
            {
                CollectFiles(entry, relative, files);
            }
            else if (File.Exists(entry))
            {
                files.Add((entry, relative));
            }
        }
    }

    private static bool IsSkillLocation(string relative)
    {
        var segments = relative.Split('/');
        return segments switch
        {
            [SkillFileName] => true,
            [_, SkillFileName] => true,
            ["skills", _, SkillFileName] => true,
            _ => false,
        };
    }
}
