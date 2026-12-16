using System.Text.RegularExpressions;
using Autobots.Agent.Integrations;
using Autobots.Api.Skills;
using Autobots.Auth;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json.Linq;

namespace Autobots.Api.Integrations;

/// <summary>The two public GitHub addresses that an import reads. Tests point them at a fake server.</summary>
public sealed class GitHubImportOptions
{
    public string ApiUrl { get; set; } = "https://api.github.com";

    public string RawUrl { get; set; } = "https://raw.githubusercontent.com";
}

public sealed record GitHubImportRequest(string? Source);

/// <param name="Skipped">What the import left out, each with the reason, in plain words.</param>
public sealed record GitHubImportResult(string Repository, string Commit, IReadOnlyList<string> Skills, IReadOnlyList<string> Servers, IReadOnlyList<string> Skipped);

/// <summary>
/// Reads skills and remote MCP servers from a public GitHub repository. Only text is read, and no code from the repository runs.
/// The two GitHub hosts are fixed, so a source cannot make the server call another address.
/// </summary>
internal sealed partial class GitHubImport(IHttpClientFactory http, GitHubImportOptions options, AutobotsDbContext db, IntegrationService integrations)
{
    public const string HttpClientName = "github-import";
    private const int MaxTreeBytes = 4_000_000;
    private const int MaxFileBytes = 100_000;
    private const int MaxSkills = 20;
    private const int MaxServers = 10;

    private static readonly string[] McpFiles = [".mcp.json", "mcp.json"];

    private sealed record Source(string Owner, string Repo, string? Ref, string Path);

    [GeneratedRegex(@"^[A-Za-z0-9_.-]+$")]
    private static partial Regex Name();

    [GeneratedRegex(@"^[A-Za-z0-9_./+-]{1,200}$")]
    private static partial Regex RefName();

    [GeneratedRegex(@"\.(md|mdx|txt|json|ya?ml|csv)$", RegexOptions.IgnoreCase)]
    private static partial Regex TextFile();

    public async Task<GitHubImportResult> ImportAsync(Guid spaceId, string? text, CancellationToken ct)
    {
        var source = Parse(text);
        var client = http.CreateClient(HttpClientName);
        var commit = await GetAsync(client, $"{options.ApiUrl.TrimEnd('/')}/repos/{source.Owner}/{source.Repo}/commits?per_page=1" + (source.Ref is null ? "" : $"&sha={Uri.EscapeDataString(source.Ref)}"), 512_000, ct);
        var first = JArray.Parse(commit).FirstOrDefault();
        var sha = (string?)first?["sha"];
        var treeSha = (string?)first?["commit"]?["tree"]?["sha"];
        if (sha is null || treeSha is null || !FullSha().IsMatch(sha) || !FullSha().IsMatch(treeSha))
        {
            throw new InvalidRequestException("This repository, or this reference, was not found.");
        }

        var tree = JObject.Parse(await GetAsync(client, $"{options.ApiUrl.TrimEnd('/')}/repos/{source.Owner}/{source.Repo}/git/trees/{treeSha}?recursive=1", MaxTreeBytes, ct));
        if ((bool?)tree["truncated"] == true || tree["tree"] is not JArray entries)
        {
            throw new InvalidRequestException("This repository has too many files to read.");
        }

        var prefix = source.Path.Length == 0 ? "" : source.Path + "/";
        var files = entries.OfType<JObject>()
            .Where(e => (string?)e["type"] == "blob" && (string?)e["mode"] != "120000" && ((string?)e["path"])?.StartsWith(prefix, StringComparison.Ordinal) == true)
            .ToDictionary(e => ((string)e["path"]!)[prefix.Length..], e => (long?)e["size"] ?? 0);

        var skipped = new List<string>();
        var skills = await ImportSkillsAsync(spaceId, client, source, sha, files, skipped, ct);
        var servers = await ImportServersAsync(spaceId, client, source, sha, files, skipped, ct);
        if (skills.Count == 0 && servers.Count == 0 && skipped.Count == 0)
        {
            throw new InvalidRequestException("This repository has no skill and no remote MCP server that can be imported.");
        }

        return new GitHubImportResult($"{source.Owner}/{source.Repo}", sha, skills, servers, skipped);
    }

    [GeneratedRegex("^[a-f0-9]{40}$")]
    private static partial Regex FullSha();

    private async Task<List<string>> ImportSkillsAsync(Guid spaceId, HttpClient client, Source source, string sha, Dictionary<string, long> files, List<string> skipped, CancellationToken ct)
    {
        var added = new List<string>();
        var folders = files.Keys
            .Where(p => p == "SKILL.md" || (p.EndsWith("/SKILL.md", StringComparison.Ordinal) && p.Split('/').Length == 3 && p.StartsWith("skills/", StringComparison.Ordinal)))
            .Select(p => p == "SKILL.md" ? "" : p[..^"SKILL.md".Length])
            .Order(StringComparer.Ordinal)
            .ToList();
        foreach (var folder in folders)
        {
            if (added.Count >= MaxSkills)
            {
                skipped.Add($"More than {MaxSkills} skills. The rest were left out.");
                break;
            }

            if (files[folder + "SKILL.md"] > MaxFileBytes)
            {
                skipped.Add($"{folder}SKILL.md is too large.");
                continue;
            }

            var document = await RawAsync(client, source, sha, folder + "SKILL.md", ct);
            var (meta, body) = SplitFrontmatter(document);
            var name = meta.GetValueOrDefault("name") ?? (folder.Length > 0 ? folder.TrimEnd('/').Split('/')[^1] : source.Repo);
            var companions = new List<SkillFileDto>();
            foreach (var path in files.Keys.Where(p => folder.Length == 0 ? p.Contains('/', StringComparison.Ordinal) && p.StartsWith("references/", StringComparison.Ordinal) : p.StartsWith(folder, StringComparison.Ordinal) && p != folder + "SKILL.md")
                .Where(p => TextFile().IsMatch(p) && files[p] <= MaxFileBytes).Order(StringComparer.Ordinal).Take(SkillExtensions.MaxFiles))
            {
                companions.Add(new SkillFileDto(path[folder.Length..], await RawAsync(client, source, sha, path, ct)));
            }

            try
            {
                var skill = SkillExtensions.Validate(spaceId, new SkillRequest(name, meta.GetValueOrDefault("description"), body, companions));
                if (await db.Skills.AnyAsync(s => s.SpaceId == spaceId && EF.Functions.ILike(s.Name, LikePattern.Escape(skill.Name)), ct))
                {
                    skipped.Add($"The skill {skill.Name} exists already.");
                    continue;
                }

                db.Skills.Add(skill);
                await db.SaveChangesAsync(ct);
                added.Add(skill.Name);
            }
            catch (InvalidRequestException e)
            {
                skipped.Add($"The skill {name} was left out. {e.Message}");
            }
        }

        return added;
    }

    private async Task<List<string>> ImportServersAsync(Guid spaceId, HttpClient client, Source source, string sha, Dictionary<string, long> files, List<string> skipped, CancellationToken ct)
    {
        var added = new List<string>();
        var file = McpFiles.FirstOrDefault(files.ContainsKey);
        if (file is null || files[file] > MaxFileBytes)
        {
            return added;
        }

        JObject document;
        try
        {
            document = JObject.Parse(await RawAsync(client, source, sha, file, ct));
        }
        catch (Newtonsoft.Json.JsonException)
        {
            skipped.Add($"{file} is not valid JSON.");
            return added;
        }

        var servers = (document["mcpServers"] ?? document) as JObject ?? [];
        foreach (var (name, value) in servers)
        {
            if (added.Count >= MaxServers)
            {
                skipped.Add($"More than {MaxServers} servers. The rest were left out.");
                break;
            }

            if (value is not JObject server || (string?)server["url"] is not { Length: > 0 } url)
            {
                skipped.Add($"The server {name} runs a local program. Only remote servers can be imported.");
                continue;
            }

            try
            {
                var headers = (server["headers"] as JObject)?.Properties().Where(p => p.Value.Type == JTokenType.String && !((string)p.Value!).Contains("${", StringComparison.Ordinal))
                    .ToDictionary(p => p.Name, p => (string)p.Value!);
                await integrations.CreateAsync(spaceId, new IntegrationRequest(null, name, IntegrationCatalog.Http, url, null, null, null, headers is { Count: > 0 } ? headers : null), ct);
                added.Add(name);
            }
            catch (ClientException e)
            {
                skipped.Add($"The server {name} was left out. {e.Message}");
            }
        }

        return added;
    }

    private static async Task<string> GetAsync(HttpClient client, string url, int maxBytes, CancellationToken ct)
    {
        try
        {
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidRequestException(response.StatusCode == System.Net.HttpStatusCode.NotFound
                    ? "This repository, or this file, was not found."
                    : $"GitHub answered with status {(int)response.StatusCode}. Try again later.");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            var buffer = new byte[maxBytes + 1];
            var length = 0;
            while (length < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(length), ct);
                if (read == 0)
                {
                    break;
                }

                length += read;
            }

            return length > maxBytes ? throw new InvalidRequestException("A file from GitHub is too large.") : System.Text.Encoding.UTF8.GetString(buffer, 0, length);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new InvalidRequestException("GitHub did not answer. Try again later.");
        }
    }

    private Task<string> RawAsync(HttpClient client, Source source, string sha, string path, CancellationToken ct)
    {
        var full = source.Path.Length == 0 ? path : $"{source.Path}/{path}";
        return GetAsync(client, $"{options.RawUrl.TrimEnd('/')}/{source.Owner}/{source.Repo}/{sha}/{string.Join('/', full.Split('/').Select(Uri.EscapeDataString))}", MaxFileBytes, ct);
    }

    /// <summary>Reads the <c>name</c> and <c>description</c> lines of the header of a SKILL.md file. The rest is the instructions.</summary>
    internal static (Dictionary<string, string> Meta, string Body) SplitFrontmatter(string document)
    {
        var text = document.Replace("\r\n", "\n", StringComparison.Ordinal).TrimStart('\uFEFF');
        var meta = new Dictionary<string, string>();
        if (!text.StartsWith("---\n", StringComparison.Ordinal))
        {
            return (meta, text);
        }

        var end = text.IndexOf("\n---", 4, StringComparison.Ordinal);
        if (end < 0)
        {
            return (meta, text);
        }

        foreach (var line in text[4..end].Split('\n'))
        {
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0 && !char.IsWhiteSpace(line[0]))
            {
                meta[line[..colon].Trim()] = line[(colon + 1)..].Trim().Trim('"', '\'');
            }
        }

        var rest = text[(end + 4)..];
        return (meta, rest.TrimStart('\n'));
    }

    /// <summary>Accepts <c>owner/repo[@ref][/path]</c> and a <c>github.com</c> address, with <c>/tree/ref/path</c> for a folder.</summary>
    private static Source Parse(string? text)
    {
        var input = text?.Trim() ?? "";
        if (input.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
        {
            var parts = input["https://github.com/".Length..].TrimEnd('/').Split('/');
            if (parts.Length >= 4 && parts[2] == "tree")
            {
                input = $"{parts[0]}/{parts[1]}@{parts[3]}" + (parts.Length > 4 ? "/" + string.Join('/', parts[4..]) : "");
            }
            else if (parts.Length >= 2)
            {
                input = $"{parts[0]}/{parts[1].Replace(".git", "", StringComparison.Ordinal)}";
            }
        }

        var segments = input.Split('/');
        if (segments.Length < 2 || !Name().IsMatch(segments[0]))
        {
            throw new InvalidRequestException("Use the form owner/repo, owner/repo@ref or owner/repo/folder.");
        }

        string? reference = null;
        var repo = segments[1];
        var at = repo.IndexOf('@', StringComparison.Ordinal);
        if (at >= 0)
        {
            reference = repo[(at + 1)..];
            repo = repo[..at];
        }

        var path = string.Join('/', segments[2..]);
        var bad = segments.Length > 2 && segments[2..].Any(s => s is "" or "." or ".." || s.Contains('\\', StringComparison.Ordinal) || s.Any(char.IsControl));
        if (!Name().IsMatch(repo) || bad || (reference is not null && (!RefName().IsMatch(reference) || reference.Contains("..", StringComparison.Ordinal))))
        {
            throw new InvalidRequestException("Use the form owner/repo, owner/repo@ref or owner/repo/folder.");
        }

        return new Source(segments[0], repo, reference, path);
    }
}
