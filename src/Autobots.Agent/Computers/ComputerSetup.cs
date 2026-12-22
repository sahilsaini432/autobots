using System.Security.Cryptography;
using System.Text;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Autobots.Agent.Computers;

/// <summary>Writes the skills and MCP servers of a computer to the computer. The model takes no part in this.</summary>
public sealed partial class ComputerSetup(AutobotsDbContext db, ComputerServers computerServers, ILogger<ComputerSetup> logger)
{
    public const string Version = "2";

    private static readonly string Script = ReadScript();

    /// <summary>Applies the skills and servers of a computer. A failure returns without a throw. The hash stays old, so the next use tries again.</summary>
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
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var taken = await db.Computers.AsNoTracking().Where(c => c.Id == computerId).Select(c => c.TakenNames).FirstOrDefaultAsync(cancellationToken) ?? [];
            var slugs = await SlugsForComputerAsync(computerId, cancellationToken);
            var servers = await computerServers.ForComputerAsync(computerId, taken, cancellationToken);
            var hash = HashOf(slugs, servers);
            var saved = await db.Computers.AsNoTracking().Where(c => c.Id == computerId).Select(c => c.SetupHash).FirstOrDefaultAsync(cancellationToken);
            if (saved == hash)
            {
                return;
            }

            if (saved is null && slugs.Count == 0 && servers.Count == 0)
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

            var spec = new JObject { ["skills"] = new JArray(), ["servers"] = new JArray() };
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

            var specServers = (JArray)spec["servers"]!;
            foreach (var server in servers)
            {
                specServers.Add(server.Type == "http"
                    ? new JObject
                    {
                        ["slug"] = server.Slug,
                        ["stamp"] = server.Stamp,
                        ["type"] = "http",
                        ["url"] = server.Url,
                        ["headers"] = NameMap(server.Variables),
                    }
                    : new JObject
                    {
                        ["slug"] = server.Slug,
                        ["stamp"] = server.Stamp,
                        ["type"] = "stdio",
                        ["command"] = server.Command,
                        ["args"] = new JArray(server.Args),
                        ["env"] = NameMap(server.Variables),
                    });
            }

            var specPath = $"/tmp/autobots/setup/spec-{Guid.NewGuid()}.json";
            await SandboxFiles.WriteBytesAsync(provider, handle, specPath, Encoding.UTF8.GetBytes(spec.ToString(Formatting.None)), cancellationToken);
            var applyResult = await provider.ExecAsync(handle, ["python3", "-I", "-c", Script, "apply", specPath], null, cancellationToken);
            if (applyResult.ExitCode != 0)
            {
                throw new InvalidOperationException($"The setup apply command failed with exit code {applyResult.ExitCode}.");
            }

            var conflicts = ParseNames(applyResult.Output, "conflicts");
            var serverConflicts = ParseNames(applyResult.Output, "serverConflicts");
            var unreadable = ParseNames(applyResult.Output, "unreadable");
            if (conflicts.Count > 0)
            {
                LogConflicts(logger, computerId, string.Join(", ", conflicts));
            }

            if (serverConflicts.Count > 0)
            {
                LogServerConflicts(logger, computerId, string.Join(", ", serverConflicts));
            }

            if (unreadable.Count > 0)
            {
                LogUnreadable(logger, computerId, string.Join(", ", unreadable));
            }

            if (conflicts.Count == 0 && serverConflicts.Count == 0)
            {
                await db.Computers.Where(c => c.Id == computerId).ExecuteUpdateAsync(s => s.SetProperty(c => c.SetupHash, hash), cancellationToken);
                return;
            }

            await SaveTakenNamesAsync(computerId, conflicts, serverConflicts, cancellationToken);
        }
    }

    private async Task SaveTakenNamesAsync(Guid computerId, IReadOnlyList<string> conflicts, IReadOnlyList<string> serverConflicts, CancellationToken cancellationToken)
    {
        var current = await db.Computers.AsNoTracking().Where(c => c.Id == computerId).Select(c => c.TakenNames).FirstOrDefaultAsync(cancellationToken) ?? [];
        var names = new List<string>(current);
        foreach (var slug in conflicts)
        {
            AddTaken(names, $"skill:{slug}");
        }

        foreach (var slug in serverConflicts)
        {
            AddTaken(names, $"server:{slug}");
        }

        if (names.Count != current.Count)
        {
            await db.Computers.Where(c => c.Id == computerId).ExecuteUpdateAsync(s => s.SetProperty(c => c.TakenNames, names), cancellationToken);
        }
    }

    private static void AddTaken(List<string> names, string taken)
    {
        if (!names.Contains(taken, StringComparer.Ordinal))
        {
            names.Add(taken);
        }
    }

    private static JObject NameMap(IReadOnlyDictionary<string, string> variables)
    {
        var result = new JObject();
        foreach (var (name, variable) in variables.OrderBy(v => v.Key, StringComparer.Ordinal))
        {
            result[name] = variable;
        }

        return result;
    }

    /// <summary>Returns the slugs of the taken names with the prefix. Names with another prefix stay out.</summary>
    public static List<string> TakenSlugs(IReadOnlyCollection<string> taken, string prefix) =>
        [.. taken.Where(t => t.StartsWith(prefix, StringComparison.Ordinal)).Select(t => t[prefix.Length..]).Where(s => s.Length > 0)];

    /// <summary>Returns the slug of each wanted skill of a computer. The query reads id, name and creation time only.</summary>
    public async Task<IReadOnlyDictionary<Guid, string>> SlugsForComputerAsync(Guid computerId, CancellationToken cancellationToken)
    {
        var taken = await db.Computers.AsNoTracking().Where(c => c.Id == computerId).Select(c => c.TakenNames).FirstOrDefaultAsync(cancellationToken);
        var takenSlugs = TakenSlugs(taken ?? [], "skill:");
        var rows = await db.Bots.AsNoTracking()
            .Where(b => b.ComputerId == computerId && b.ArchivedAt == null && b.UsesComputer)
            .Join(db.BotSkills, b => b.Id, bs => bs.BotId, (_, bs) => bs)
            .Join(db.Skills, bs => bs.SkillId, s => s.Id, (_, s) => new { s.Id, s.Name, s.CreatedAt })
            .ToListAsync(cancellationToken);
        return Slugs(rows.DistinctBy(r => r.Id).Select(r => (r.Id, r.Name, r.CreatedAt)), takenSlugs);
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

    /// <summary>Makes a slug for each skill. Order follows creation time, then id. A second skill with the same slug gets a number. A taken slug is not used.</summary>
    public static IReadOnlyDictionary<Guid, string> Slugs(IEnumerable<(Guid Id, string Name, DateTimeOffset CreatedAt)> skills, IReadOnlyCollection<string>? taken = null)
    {
        var result = new Dictionary<Guid, string>();
        var used = new HashSet<string>(taken ?? [], StringComparer.Ordinal);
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

    private static string HashOf(IReadOnlyDictionary<Guid, string> slugs, IReadOnlyList<ComputerServer> servers)
    {
        var lines = new List<string> { Version };
        lines.AddRange(slugs.Select(pair => $"{pair.Key}:{pair.Value}").OrderBy(line => line, StringComparer.Ordinal));
        foreach (var server in servers.OrderBy(s => s.Slug, StringComparer.Ordinal))
        {
            lines.Add($"server:{server.IntegrationId}:{server.Slug}:{server.Stamp}:{server.Type}:{server.Url ?? ""}:{server.Command ?? ""}:{string.Join(",", server.Args)}:{string.Join(",", server.Variables.OrderBy(v => v.Key, StringComparer.Ordinal).Select(v => $"{v.Key}={v.Value}"))}");
        }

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

    private static List<string> ParseNames(string output, string field)
    {
        var parsed = JObject.Parse(output);
        return parsed[field] as JArray is { } names
            ? [.. names.OfType<JValue>().Where(v => v.Type == JTokenType.String).Select(v => (string)v.Value!)]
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "The setup of computer {ComputerId} has server conflicts: {Conflicts}.")]
    private static partial void LogServerConflicts(ILogger logger, Guid computerId, string conflicts);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The setup of computer {ComputerId} has unreadable files: {Files}.")]
    private static partial void LogUnreadable(ILogger logger, Guid computerId, string files);
}
