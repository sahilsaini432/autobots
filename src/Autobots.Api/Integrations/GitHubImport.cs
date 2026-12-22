using System.Text;
using System.Text.RegularExpressions;
using Autobots.Agent.Integrations;
using Autobots.Agent.Skills;
using Autobots.Auth;
using Newtonsoft.Json;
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
/// Reads skills and remote MCP servers from a public GitHub repository. No code from the repository runs.
/// The two GitHub hosts are fixed, so a source cannot make the server call another address.
/// </summary>
internal sealed partial class GitHubImport(IHttpClientFactory http, GitHubImportOptions options, IntegrationService integrations, SkillLibrary library)
{
    public const string HttpClientName = "github-import";
    private const int MaxTreeBytes = 4_000_000;
    private const int MaxMcpFileBytes = 100_000;
    private const int MaxSkills = 20;
    private const int MaxServers = 10;
    private const int ChunkBytes = 81_920;

    private static readonly string[] McpFiles = [".mcp.json", "mcp.json"];

    private sealed record Source(string Owner, string Repo, string? Ref, string Path);

    [GeneratedRegex(@"^[A-Za-z0-9_.-]+$")]
    private static partial Regex Name();

    [GeneratedRegex(@"^[A-Za-z0-9_./+-]{1,200}$")]
    private static partial Regex RefName();

    [GeneratedRegex("^[a-f0-9]{40}$")]
    private static partial Regex FullSha();

    public async Task<GitHubImportResult> ImportAsync(Guid spaceId, string? text, CancellationToken ct)
    {
        var (client, source, sha, files) = await LoadAsync(text, ct);
        var (packages, skillSkipped) = await ReadSkillsAsync(client, source, sha, files, ct);
        var installed = await library.InstallAsync(spaceId, packages, null, ct);
        var skipped = new List<string>(skillSkipped);
        skipped.AddRange(installed.Skipped);
        var servers = await ImportServersAsync(spaceId, client, source, sha, files, skipped, ct);
        if (installed.Added.Count == 0 && servers.Count == 0 && skipped.Count == 0)
        {
            throw new InvalidRequestException("This repository has no skill and no remote MCP server that can be imported.");
        }

        return new GitHubImportResult($"{source.Owner}/{source.Repo}", sha, installed.Added, servers, skipped);
    }

    public async Task<SkillInstall> ImportSkillsAsync(Guid spaceId, string? text, Guid? botId, CancellationToken ct)
    {
        var (client, source, sha, files) = await LoadAsync(text, ct);
        var (packages, skipped) = await ReadSkillsAsync(client, source, sha, files, ct);
        var installed = await library.InstallAsync(spaceId, packages, botId, ct);
        var result = new SkillInstall(installed.Added, [.. skipped, .. installed.Skipped]);
        if (result.Added.Count == 0 && result.Skipped.Count == 0)
        {
            throw new InvalidRequestException("This repository has no skill that can be imported.");
        }

        return result;
    }

    private async Task<(HttpClient Client, Source Source, string Sha, Dictionary<string, long> Files)> LoadAsync(string? text, CancellationToken ct)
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
        return (client, source, sha, files);
    }

    private async Task<(List<SkillPackage> Packages, List<string> Skipped)> ReadSkillsAsync(HttpClient client, Source source, string sha, Dictionary<string, long> files, CancellationToken ct)
    {
        var packages = new List<SkillPackage>();
        var skipped = new List<string>();
        var seen = 0;
        foreach (var folder in FindSkillFolders(files))
        {
            seen++;
            if (seen > MaxSkills)
            {
                skipped.Add($"More than {MaxSkills} skills. The rest were left out.");
                break;
            }

            var members = MemberPaths(files, folder);
            var label = folder.Length == 0 ? source.Repo : folder.TrimEnd('/').Split('/')[^1];
            if (members.Count > SkillPackage.MaxFiles)
            {
                skipped.Add($"The skill {label} was left out. A skill can have at most {SkillPackage.MaxFiles} files.");
                continue;
            }

            if (members.Any(p => files[p] > SkillPackage.MaxFileBytes))
            {
                skipped.Add($"The skill {label} was left out. One file of a package can have at most {SkillPackage.MaxFileBytes} bytes.");
                continue;
            }

            if (members.Sum(p => files[p]) > SkillPackage.MaxTotalBytes)
            {
                skipped.Add($"The skill {label} was left out. The files of one source can have at most {SkillPackage.MaxTotalBytes} bytes.");
                continue;
            }

            try
            {
                using var gate = new SemaphoreSlim(8);
                var tasks = members.Select(async path =>
                {
                    await gate.WaitAsync(ct);
                    try
                    {
                        return new SkillFile(RelativePath(path, folder), await RawAsync(client, source, sha, path, SkillPackage.MaxFileBytes, ct));
                    }
                    finally
                    {
                        gate.Release();
                    }
                }).ToArray();
                var downloaded = await Task.WhenAll(tasks);
                packages.AddRange(SkillPackage.Read(downloaded, label));
            }
            catch (InvalidRequestException e)
            {
                skipped.Add($"The skill {label} was left out. {e.Message}");
            }
        }

        return (packages, skipped);
    }

    private static List<string> FindSkillFolders(Dictionary<string, long> files)
    {
        // A SKILL.md in the root means one skill and all files belong to it.
        if (files.ContainsKey(SkillPackage.SkillFileName))
        {
            return [""];
        }

        var folders = new List<string>();
        foreach (var path in files.Keys.OrderBy(p => p, StringComparer.Ordinal))
        {
            if (!path.EndsWith("/" + SkillPackage.SkillFileName, StringComparison.Ordinal))
            {
                continue;
            }

            var folder = path[..^SkillPackage.SkillFileName.Length];
            if (IsAllowedFolder(folder))
            {
                folders.Add(folder);
            }
        }

        return folders;
    }

    private static bool IsAllowedFolder(string folder)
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

    private static List<string> MemberPaths(Dictionary<string, long> files, string folder) =>
        folder.Length == 0
            ? [.. files.Keys.Where(p => !BelowDotFolder(p)).OrderBy(p => p, StringComparer.Ordinal)]
            : [.. files.Keys.Where(p => p.StartsWith(folder, StringComparison.Ordinal)).OrderBy(p => p, StringComparer.Ordinal)];

    private static bool BelowDotFolder(string path) =>
        path.Split('/')[..^1].Any(s => s.Length > 0 && s[0] == '.');

    private static string RelativePath(string path, string folder) => folder.Length == 0 ? path : path[folder.Length..];

    private async Task<List<string>> ImportServersAsync(Guid spaceId, HttpClient client, Source source, string sha, Dictionary<string, long> files, List<string> skipped, CancellationToken ct)
    {
        var added = new List<string>();
        var file = McpFiles.FirstOrDefault(files.ContainsKey);
        if (file is null || files[file] > MaxMcpFileBytes)
        {
            return added;
        }

        JObject document;
        try
        {
            document = JObject.Parse(Encoding.UTF8.GetString(await RawAsync(client, source, sha, file, MaxMcpFileBytes, ct)));
        }
        catch (JsonException)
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

            if (value is not JObject server)
            {
                skipped.Add($"The server {name} runs a local program. Only remote servers can be imported.");
                continue;
            }

            if ((string?)server["url"] is { Length: > 0 } url)
            {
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

                continue;
            }

            if ((string?)server["command"] is not { Length: > 0 } command)
            {
                skipped.Add($"The server {name} runs a local program. Only remote servers can be imported.");
                continue;
            }

            var args = (server["args"] as JArray)?.OfType<JValue>().Where(v => v.Type == JTokenType.String).Select(v => (string)v.Value!).ToList() ?? [];
            var env = (server["env"] as JObject)?.Properties().Where(p => p.Value.Type == JTokenType.String).ToDictionary(p => p.Name, p => (string)p.Value!) ?? new Dictionary<string, string>();
            if (PlaceholderVariable(env.Values.Concat(args)) is { } variable)
            {
                skipped.Add($"The server {name} needs a value for {variable}. Add it by hand.");
                continue;
            }

            try
            {
                await integrations.CreateAsync(spaceId, new IntegrationRequest(null, name, IntegrationCatalog.Computer, null, command, args, env, null), ct);
                added.Add(name);
            }
            catch (ClientException e)
            {
                skipped.Add(e.Message == "Computers are off on this server." ? e.Message : $"The server {name} was left out. {e.Message}");
            }
        }

        return added;
    }

    private static string? PlaceholderVariable(IEnumerable<string> values)
    {
        foreach (var value in values)
        {
            var start = value.IndexOf("${", StringComparison.Ordinal);
            if (start < 0)
            {
                continue;
            }

            var end = value.IndexOf('}', start + 2);
            var inner = end < 0 ? value[(start + 2)..] : value[(start + 2)..end];
            var length = 0;
            while (length < inner.Length && (char.IsLetterOrDigit(inner[length]) || inner[length] == '_'))
            {
                length++;
            }

            return length > 0 ? inner[..length] : inner;
        }

        return null;
    }

    private static async Task<string> GetAsync(HttpClient client, string url, int maxBytes, CancellationToken ct) =>
        Encoding.UTF8.GetString(await GetBytesAsync(client, url, maxBytes, ct));

    private static async Task<byte[]> GetBytesAsync(HttpClient client, string url, int maxBytes, CancellationToken ct)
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
            using var content = new MemoryStream();
            var buffer = new byte[ChunkBytes];
            while (true)
            {
                var read = await stream.ReadAsync(buffer, ct);
                if (read == 0)
                {
                    break;
                }

                content.Write(buffer, 0, read);
                if (content.Length > maxBytes)
                {
                    throw new InvalidRequestException("A file from GitHub is too large.");
                }
            }

            return content.ToArray();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new InvalidRequestException("GitHub did not answer. Try again later.");
        }
    }

    private Task<byte[]> RawAsync(HttpClient client, Source source, string sha, string path, int maxBytes, CancellationToken ct)
    {
        var full = source.Path.Length == 0 ? path : $"{source.Path}/{path}";
        return GetBytesAsync(client, $"{options.RawUrl.TrimEnd('/')}/{source.Owner}/{source.Repo}/{sha}/{string.Join('/', full.Split('/').Select(Uri.EscapeDataString))}", maxBytes, ct);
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
