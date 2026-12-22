using System.Security.Cryptography;
using System.Text;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Autobots.Agent.Computers;

/// <summary>Writes the skills of a computer to the computer. The model takes no part in this.</summary>
public sealed partial class ComputerSetup(AutobotsDbContext db, ILogger<ComputerSetup> logger)
{
    public const string Version = "1";

    private static readonly string Script = ReadScript();

    /// <summary>Applies the skills of a computer. A failure returns without a throw. The hash stays old, so the next use tries again.</summary>
    public async Task ApplyAsync(ISandboxProvider provider, string handle, Guid computerId, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            await ApplyCoreAsync(provider, handle, computerId, timeout.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            LogSetupFailed(logger, computerId, e);
        }
    }

    private async Task ApplyCoreAsync(ISandboxProvider provider, string handle, Guid computerId, CancellationToken cancellationToken)
    {
        var slugs = await SlugsForComputerAsync(computerId, cancellationToken);
        var hash = HashOf(slugs);
        var saved = await db.Computers.AsNoTracking().Where(c => c.Id == computerId).Select(c => c.SetupHash).FirstOrDefaultAsync(cancellationToken);
        if (saved == hash)
        {
            return;
        }

        if (saved is null && slugs.Count == 0)
        {
            return;
        }

        var stateResult = await provider.ExecAsync(handle, ["python3", "-I", "-c", Script, "state"], null, cancellationToken);
        if (stateResult.ExitCode != 0)
        {
            throw new InvalidOperationException($"The setup state command failed with exit code {stateResult.ExitCode}.");
        }

        var installed = ParseState(stateResult.Output);
        var entries = new List<(Guid Id, string Slug, string? PackagePath)>();
        foreach (var (id, slug) in slugs)
        {
            if (installed.TryGetValue(slug, out var installedId) && installedId == id.ToString())
            {
                entries.Add((id, slug, null));
                continue;
            }

            var skill = await db.Skills.AsNoTracking().FirstAsync(s => s.Id == id, cancellationToken);
            var package = new JArray();
            foreach (var file in skill.Files.OfType<JObject>())
            {
                package.Add(file.DeepClone());
            }

            if (!package.OfType<JObject>().Any(f => (string?)f["path"] == "SKILL.md"))
            {
                package.Insert(0, new JObject { ["path"] = "SKILL.md", ["content"] = SkillMd(slug, skill) });
            }

            var packagePath = $"/tmp/autobots/setup/{id}.json";
            await SandboxFiles.WriteBytesAsync(provider, handle, packagePath, Encoding.UTF8.GetBytes(package.ToString(Formatting.None)), cancellationToken);
            entries.Add((id, slug, packagePath));
        }

        var spec = new JObject { ["skills"] = new JArray() };
        var specSkills = (JArray)spec["skills"]!;
        foreach (var (id, slug, packagePath) in entries)
        {
            specSkills.Add(new JObject
            {
                ["id"] = id.ToString(),
                ["slug"] = slug,
                ["package"] = packagePath is null ? JValue.CreateNull() : JToken.FromObject(packagePath),
            });
        }

        var specPath = $"/tmp/autobots/setup/spec-{Guid.NewGuid()}.json";
        await SandboxFiles.WriteBytesAsync(provider, handle, specPath, Encoding.UTF8.GetBytes(spec.ToString(Formatting.None)), cancellationToken);
        var applyResult = await provider.ExecAsync(handle, ["python3", "-I", "-c", Script, "apply", specPath], null, cancellationToken);
        if (applyResult.ExitCode != 0)
        {
            throw new InvalidOperationException($"The setup apply command failed with exit code {applyResult.ExitCode}.");
        }

        var conflicts = ParseConflicts(applyResult.Output);
        if (conflicts.Count > 0)
        {
            LogConflicts(logger, computerId, string.Join(", ", conflicts));
        }

        await db.Computers.Where(c => c.Id == computerId).ExecuteUpdateAsync(s => s.SetProperty(c => c.SetupHash, hash), cancellationToken);
    }

    /// <summary>Returns the slug of each wanted skill of a computer. The query reads id, name and creation time only.</summary>
    public async Task<IReadOnlyDictionary<Guid, string>> SlugsForComputerAsync(Guid computerId, CancellationToken cancellationToken)
    {
        var rows = await db.Bots.AsNoTracking()
            .Where(b => b.ComputerId == computerId && b.ArchivedAt == null && b.UsesComputer)
            .Join(db.BotSkills, b => b.Id, bs => bs.BotId, (_, bs) => bs)
            .Join(db.Skills, bs => bs.SkillId, s => s.Id, (_, s) => new { s.Id, s.Name, s.CreatedAt })
            .ToListAsync(cancellationToken);
        return Slugs(rows.DistinctBy(r => r.Id).Select(r => (r.Id, r.Name, r.CreatedAt)));
    }

    /// <summary>Returns the slug of each skill of a bot. A bot with a computer uses the skills of the computer. A bot without a computer uses its own skills.</summary>
    public async Task<IReadOnlyDictionary<Guid, string>> SlugsForBotAsync(Guid botId, CancellationToken cancellationToken)
    {
        var computerId = await db.Bots.AsNoTracking().Where(b => b.Id == botId).Select(b => b.ComputerId).FirstOrDefaultAsync(cancellationToken);
        if (computerId is { } id)
        {
            return await SlugsForComputerAsync(id, cancellationToken);
        }

        var rows = await db.BotSkills.AsNoTracking()
            .Where(bs => bs.BotId == botId)
            .Join(db.Skills, bs => bs.SkillId, s => s.Id, (_, s) => new { s.Id, s.Name, s.CreatedAt })
            .ToListAsync(cancellationToken);
        return Slugs(rows.DistinctBy(r => r.Id).Select(r => (r.Id, r.Name, r.CreatedAt)));
    }

    /// <summary>Makes a slug for each skill. Order follows creation time, then id. A second skill with the same slug gets a number.</summary>
    public static IReadOnlyDictionary<Guid, string> Slugs(IEnumerable<(Guid Id, string Name, DateTimeOffset CreatedAt)> skills)
    {
        var result = new Dictionary<Guid, string>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, name, _) in skills.OrderBy(s => s.CreatedAt).ThenBy(s => s.Id))
        {
            var baseSlug = BaseSlug(name);
            var slug = baseSlug;
            for (var number = 2; !used.Add(slug); number++)
            {
                var suffix = $"-{number}";
                var stem = baseSlug.Length > 60 - suffix.Length ? baseSlug[..(60 - suffix.Length)].TrimEnd('-') : baseSlug;
                slug = (stem.Length == 0 ? "skill" : stem) + suffix;
            }

            result[id] = slug;
        }

        return result;
    }

    private static string BaseSlug(string name)
    {
        var text = new StringBuilder();
        foreach (var c in name.ToLowerInvariant())
        {
            if (c is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                text.Append(c);
            }
            else if (text.Length > 0 && text[^1] != '-')
            {
                text.Append('-');
            }
        }

        var slug = text.ToString().Trim('-');
        if (slug.Length > 60)
        {
            slug = slug[..60].TrimEnd('-');
        }

        return slug.Length == 0 ? "skill" : slug;
    }

    private static string HashOf(IReadOnlyDictionary<Guid, string> slugs)
    {
        var lines = slugs.Select(pair => $"{pair.Key}:{pair.Value}").OrderBy(line => line, StringComparer.Ordinal).ToList();
        lines.Insert(0, Version);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", lines)))).ToLowerInvariant();
    }

    private static string SkillMd(string slug, Skill skill)
    {
        var description = string.IsNullOrWhiteSpace(skill.Description) ? skill.Name : skill.Description;
        return $"---\nname: {JsonConvert.ToString(slug)}\ndescription: {JsonConvert.ToString(description)}\n---\n\n{skill.Instructions.Trim()}";
    }

    private static Dictionary<string, string> ParseState(string output)
    {
        var parsed = JObject.Parse(output);
        var skills = parsed["skills"] as JObject ?? throw new InvalidOperationException("The setup state output has no skills.");
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in skills)
        {
            if (pair.Value is JValue { Type: JTokenType.String } value && value.Value is string id)
            {
                result[pair.Key] = id;
            }
        }

        return result;
    }

    private static List<string> ParseConflicts(string output)
    {
        var parsed = JObject.Parse(output);
        return parsed["conflicts"] as JArray is { } conflicts
            ? [.. conflicts.OfType<JValue>().Where(v => v.Type == JTokenType.String).Select(v => (string)v.Value!)]
            : [];
    }

    private static string ReadScript()
    {
        using var stream = typeof(ComputerSetup).Assembly.GetManifestResourceStream("computer-setup.py")
            ?? throw new InvalidOperationException("The setup program is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The setup of computer {ComputerId} failed.")]
    private static partial void LogSetupFailed(ILogger logger, Guid computerId, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The setup of computer {ComputerId} has conflicts: {Conflicts}.")]
    private static partial void LogConflicts(ILogger logger, Guid computerId, string conflicts);
}
