using System.IO.Compression;
using Microsoft.AspNetCore.Http;

namespace Autobots.Web.Services;

/// <summary>Turns an uploaded zip file or folder into one zip and installs the skills it holds.</summary>
public static class SkillUpload
{
    /// <summary>The most bytes of the uploaded files. The API refuses more.</summary>
    private const long MaxTotalBytes = 5_000_000;

    /// <summary>
    /// Builds one zip from the uploaded files. A single file that ends with .zip goes through unchanged.
    /// Any other selection is a folder upload: the browser sends the relative path as the file name, so the
    /// zip holds those paths. Returns the zip, or the error text for the person.
    /// </summary>
    public static async Task<(MemoryStream? Zip, string? Error)> ToZipAsync(IReadOnlyList<IFormFile> files, CancellationToken cancellationToken)
    {
        if (files.Count == 0)
        {
            return (null, "Choose a zip file or a folder.");
        }

        long total = 0;
        foreach (var file in files)
        {
            total += file.Length;
        }

        if (total > MaxTotalBytes)
        {
            return (null, "A skill can have at most 5 MB of files.");
        }

        if (files.Count == 1 && files[0].FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            var zip = new MemoryStream();
            await using var source = files[0].OpenReadStream();
            await source.CopyToAsync(zip, cancellationToken);
            zip.Position = 0;
            return (zip, null);
        }

        // The caller owns the zip and closes it after the install.
        var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var file in files)
            {
                var entry = archive.CreateEntry(file.FileName.Replace('\\', '/'));
                await using var source = file.OpenReadStream();
                await using var target = entry.Open();
                await source.CopyToAsync(target, cancellationToken);
            }
        }

        buffer.Position = 0;
        return (buffer, null);
    }

    /// <summary>
    /// Installs the skills of the first source that has a value: the zip file, then the folder, then the GitHub
    /// repository. Returns the outcome so each controller can show it or redirect.
    /// </summary>
    public static async Task<SkillInstallOutcome> InstallAsync(
        IKnowledgeApiClient knowledge, Guid spaceId, Guid? botId, IFormFile? zip, IReadOnlyList<IFormFile>? folder, string? source, CancellationToken cancellationToken)
    {
        if (zip is { Length: > 0 })
        {
            var (zipStream, error) = await ToZipAsync([zip], cancellationToken);
            return error is null
                ? await knowledge.InstallSkillsAsync(spaceId, botId, zipStream!, cancellationToken)
                : new SkillInstallOutcome(error, [], []);
        }

        if (folder is { Count: > 0 })
        {
            var (zipStream, error) = await ToZipAsync(folder, cancellationToken);
            return error is null
                ? await knowledge.InstallSkillsAsync(spaceId, botId, zipStream!, cancellationToken)
                : new SkillInstallOutcome(error, [], []);
        }

        if (!string.IsNullOrWhiteSpace(source))
        {
            return await knowledge.InstallSkillsFromGitHubAsync(spaceId, botId, source.Trim(), cancellationToken);
        }

        return new SkillInstallOutcome("Choose a zip file, a folder or a GitHub repository.", [], []);
    }
}
