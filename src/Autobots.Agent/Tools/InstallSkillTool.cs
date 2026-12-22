using System.Text;
using Autobots.Agent.Computers;
using Autobots.Agent.Integrations;
using Autobots.Agent.Skills;
using Autobots.Auth;
using Autobots.Data.Persistence;
using Autobots.Data.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;

namespace Autobots.Agent.Tools;

/// <summary>Installs a skill from one of four sources and attaches it to the bot.</summary>
public sealed class InstallSkillTool : ITool
{
    private static readonly string PackScript = ReadScript();

    public ToolDefinition Definition => InstallSkillDefinition.Value;

    public bool IsAvailable => true;

    public bool AsksFirst => true;

    public TimeSpan? Timeout => TimeSpan.FromSeconds(180);

    public async Task<ToolOutput> RunAsync(JObject arguments, ToolContext context, CancellationToken cancellationToken)
    {
        try
        {
            var db = context.Services.GetRequiredService<AutobotsDbContext>();
            if (!await db.SpaceMembers.AnyAsync(m => m.SpaceId == context.SpaceId && m.AccountId == context.AccountId, cancellationToken))
            {
                throw new ToolInputException("Only a member of the space can install a skill.");
            }

            var libraryName = Text(arguments["library_name"]);
            var github = Text(arguments["github"]);
            var chatFile = Text(arguments["chat_file"]);
            var computerFolder = Text(arguments["computer_folder"]);
            var sources = new[] { libraryName, github, chatFile, computerFolder }.Count(v => v is { Length: > 0 });
            if (sources != 1)
            {
                throw new ToolInputException("Give exactly one of library_name, github, chat_file, or computer_folder.");
            }

            var usesComputer = await db.Bots.AsNoTracking().Where(b => b.Id == context.BotId).Select(b => b.UsesComputer).FirstOrDefaultAsync(cancellationToken);
            SkillInstall install = libraryName is { Length: > 0 }
                ? await InstallLibraryAsync(context, db, libraryName, cancellationToken)
                : github is { Length: > 0 }
                    ? await context.Services.GetRequiredService<GitHubImport>().ImportSkillsAsync(context.SpaceId, github, context.BotId, cancellationToken)
                    : chatFile is { Length: > 0 }
                        ? await InstallChatFileAsync(context, db, chatFile, cancellationToken)
                        : await InstallComputerFolderAsync(context, computerFolder!, usesComputer, cancellationToken);

            await context.Services.GetRequiredService<ComputerService>().SetupIfRunningAsync(context.BotId, cancellationToken);
            return new ToolOutput(Format(install, usesComputer), ToolsChanged: true);
        }
        catch (ClientException e)
        {
            throw new ToolInputException(e.Message);
        }
    }

    private static async Task<SkillInstall> InstallLibraryAsync(ToolContext context, AutobotsDbContext db, string name, CancellationToken cancellationToken)
    {
        var skill = await db.Skills.AsNoTracking()
            .Where(s => s.SpaceId == context.SpaceId && EF.Functions.ILike(s.Name, LikePattern.Escape(name)))
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new ToolInputException($"The space has no skill with the name {name}.");
        await context.Services.GetRequiredService<SkillLibrary>().AttachAsync(context.BotId, skill.Id, cancellationToken);
        return new SkillInstall([skill.Name], []);
    }

    private static async Task<SkillInstall> InstallChatFileAsync(ToolContext context, AutobotsDbContext db, string fileName, CancellationToken cancellationToken)
    {
        var attachment = await (from a in db.Attachments
                                join m in db.Messages on a.MessageId equals m.Id
                                where m.ThreadId == context.ThreadId && m.Role == "user" && a.SpaceId == context.SpaceId
                                    && EF.Functions.ILike(a.FileName, LikePattern.Escape(fileName))
                                orderby m.Seq descending, a.CreatedAt descending
                                select a).FirstOrDefaultAsync(cancellationToken)
            ?? throw new ToolInputException($"This chat has no file with the name {fileName}.");
        if (attachment.SizeBytes > SkillPackage.MaxTotalBytes)
        {
            throw new ToolInputException($"The file {fileName} has {attachment.SizeBytes} bytes. A skill package can have at most {SkillPackage.MaxTotalBytes} bytes.");
        }

        using var stream = await context.Services.GetRequiredService<IObjectStore>().OpenAsync("attachments/" + attachment.StorageKey, cancellationToken)
            ?? throw new ToolInputException($"The file {fileName} does not exist.");
        var packages = fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
            ? SkillPackage.ReadZip(stream)
            : Path.GetFileName(fileName).Equals(SkillPackage.SkillFileName, StringComparison.OrdinalIgnoreCase)
                ? SkillPackage.Read([new SkillFile(SkillPackage.SkillFileName, ReadAll(stream))], "skill")
                : throw new ToolInputException($"The file {fileName} is not a zip package and not a SKILL.md file.");
        return await context.Services.GetRequiredService<SkillLibrary>().InstallAsync(context.SpaceId, packages, context.BotId, cancellationToken);
    }

    private static async Task<SkillInstall> InstallComputerFolderAsync(ToolContext context, string folder, bool usesComputer, CancellationToken cancellationToken)
    {
        if (!usesComputer)
        {
            throw new ToolInputException("This bot has no computer.");
        }

        var computers = context.Services.GetRequiredService<ComputerService>();
        var computer = await computers.OpenAsync(context.BotId, cancellationToken);
        var zipPath = $"/tmp/autobots/install/{Guid.NewGuid():N}.zip";
        try
        {
            try
            {
                var resolved = ComputerTool.Resolve(ComputerTool.HomePath(folder));
                var packed = await computer.Provider.ExecAsync(computer.Handle, ["python3", "-I", "-c", PackScript, resolved, zipPath, SkillPackage.MaxFileBytes.ToString(), SkillPackage.MaxTotalBytes.ToString()], null, cancellationToken);
                if (packed.ExitCode != 0)
                {
                    throw new ToolInputException(string.IsNullOrWhiteSpace(packed.Error) ? $"Cannot pack the folder {folder}." : packed.Error.Trim());
                }

                var zip = await SandboxFiles.ReadBytesAsync(computer.Provider, computer.Handle, zipPath, SkillPackage.MaxTotalBytes, cancellationToken);
                using var stream = new MemoryStream(zip);
                var packages = SkillPackage.ReadZip(stream);
                return await context.Services.GetRequiredService<SkillLibrary>().InstallAsync(context.SpaceId, packages, context.BotId, cancellationToken);
            }
            finally
            {
                try
                {
                    await computer.Provider.ExecAsync(computer.Handle, ["rm", "-f", "--", zipPath], null, CancellationToken.None);
                }
                catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
                {
                }
            }
        }
        finally
        {
            await computers.TouchAsync(computer.ComputerId, CancellationToken.None);
        }
    }

    private static string ReadScript()
    {
        using var stream = typeof(InstallSkillTool).Assembly.GetManifestResourceStream("pack-skill.py")
            ?? throw new InvalidOperationException("The pack program is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static string? Text(JToken? token) => ((string?)token)?.Trim();

    private static byte[] ReadAll(Stream stream)
    {
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static string Format(SkillInstall install, bool usesComputer)
    {
        var text = new StringBuilder();
        if (install.Added.Count > 0)
        {
            text.AppendLine($"Installed: {string.Join(", ", install.Added)}.");
        }

        foreach (var skipped in install.Skipped)
        {
            text.AppendLine($"Skipped: {skipped}");
        }

        if (install.Added.Count == 0 && install.Skipped.Count == 0)
        {
            text.AppendLine("No skills were installed.");
        }

        if (install.Skipped.Any(s => s.Contains("is in the library already", StringComparison.Ordinal)))
        {
            text.AppendLine("Use library_name to turn the existing skill on for this bot.");
        }

        text.AppendLine("Use load_skill with the name of an installed skill to load it now.");
        if (usesComputer && install.Added.Count > 0)
        {
            text.AppendLine("The coding CLIs on the computer have the installed skills.");
        }

        return text.ToString().Trim();
    }
}
