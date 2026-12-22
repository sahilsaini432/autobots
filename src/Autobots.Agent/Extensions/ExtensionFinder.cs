using System.Text;
using System.Text.RegularExpressions;
using Autobots.Agent.Integrations;
using Autobots.Agent.Skills;
using Autobots.Agent.Tools;
using Autobots.Auth;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Autobots.Agent.Extensions;

/// <param name="InstallTool">The name of the install tool for this result.</param>
/// <param name="RequiredHeaders">The names of the required headers of a remote server. The values stay unknown.</param>
/// <param name="RequiredVariables">The names of the required environment variables of a package. The values stay unknown.</param>
/// <param name="Stars">The number of stars of a GitHub repository. Null for other sources.</param>
public sealed record ExtensionResult(
    string Name,
    string Description,
    string Source,
    string InstallTool,
    JObject InstallArguments,
    bool HasIt = false,
    IReadOnlyList<string>? RequiredHeaders = null,
    IReadOnlyList<string>? RequiredVariables = null,
    int? Stars = null);

/// <param name="FailedSources">The public sources that failed, one name for each source.</param>
public sealed record ExtensionFindResult(IReadOnlyList<ExtensionResult> Results, IReadOnlyList<string> FailedSources);

/// <summary>Finds skills and servers in the library of a space, in the built-in catalog and in public sources. The search reads only.</summary>
public sealed partial class ExtensionFinder(AutobotsDbContext db, McpOptions mcp, SkillOptions skills, GitHubImportOptions github, WebToolOptions web)
{
    public const int MaxResults = 10;
    private const int MaxDescription = 200;
    private const int MaxBytes = 1_000_000;
    private const int MaxName = 80;

    [GeneratedRegex(@"^[@A-Za-z0-9][A-Za-z0-9._/@+-]{0,200}$")]
    private static partial Regex Identifier();

    [GeneratedRegex("^[a-f0-9]{40}$")]
    private static partial Regex FullSha();

    public async Task<ExtensionFindResult> FindAsync(Guid spaceId, Guid botId, string kind, string query, CancellationToken ct)
    {
        var kindText = kind.Trim().ToLowerInvariant();
        var text = query.Trim();
        if (kindText is not ("skill" or "server") || text.Length is < 2 or > 100)
        {
            throw new InvalidRequestException("The kind must be skill or server, and the query must have 2 to 100 characters.");
        }

        var results = new List<ExtensionResult>();
        var failed = new List<string>();
        if (kindText == "skill")
        {
            results.AddRange(await LibrarySkillsAsync(spaceId, botId, text, ct));
        }
        else
        {
            results.AddRange(await LibraryIntegrationsAsync(spaceId, botId, text, ct));
        }

        if (kindText == "server")
        {
            // A stdio server runs on the computer of the bot, so a bot without a computer never sees it.
            var usesComputer = await db.Bots.AsNoTracking().Where(b => b.Id == botId).Select(b => b.UsesComputer).FirstOrDefaultAsync(ct);
            results.AddRange(CatalogResults(text, usesComputer));
            var registry = await RegistryAsync(text, usesComputer, ct);
            results.AddRange(registry.Results);
            failed.AddRange(registry.Failed);
        }
        else if (skills.PublicSearch)
        {
            var catalog = await CatalogSkillsAsync(text, ct);
            results.AddRange(catalog.Results);
            failed.AddRange(catalog.Failed);
            if (results.Count == 0)
            {
                var search = await GitHubAsync(text, ct);
                results.AddRange(search.Results);
                failed.AddRange(search.Failed);
            }
        }

        return new ExtensionFindResult([.. results.Take(MaxResults)], failed);
    }

    private async Task<List<ExtensionResult>> LibrarySkillsAsync(Guid spaceId, Guid botId, string query, CancellationToken ct)
    {
        var pattern = "%" + LikePattern.Escape(query) + "%";
        var rows = await db.Skills.AsNoTracking()
            .Where(s => s.SpaceId == spaceId && (EF.Functions.ILike(s.Name, pattern) || EF.Functions.ILike(s.Description, pattern)))
            .OrderBy(s => s.Name)
            .ToListAsync(ct);
        var attached = await db.BotSkills.AsNoTracking()
            .Where(b => b.BotId == botId)
            .Select(b => b.SkillId)
            .ToListAsync(ct);
        return [.. rows.Select(s => new ExtensionResult(
            s.Name, Cut(s.Description), "library",
            InstallSkillDefinition.Value.Name,
            new JObject { ["library_name"] = s.Name },
            HasIt: attached.Contains(s.Id)))];
    }

    private async Task<List<ExtensionResult>> LibraryIntegrationsAsync(Guid spaceId, Guid botId, string query, CancellationToken ct)
    {
        var pattern = "%" + LikePattern.Escape(query) + "%";
        var rows = await db.Integrations.AsNoTracking()
            .Where(i => i.SpaceId == spaceId && EF.Functions.ILike(i.Name, pattern))
            .OrderBy(i => i.Name)
            .ToListAsync(ct);
        var attached = await db.BotIntegrations.AsNoTracking()
            .Where(b => b.BotId == botId)
            .Select(b => b.IntegrationId)
            .ToListAsync(ct);
        // Only the name leaves this method. An address or a configuration can hold secrets.
        return [.. rows.Select(i => new ExtensionResult(
            i.Name, "", "library",
            InstallMcpServerDefinition.Value.Name,
            new JObject { ["library_name"] = i.Name },
            HasIt: attached.Contains(i.Id)))];
    }

    private static List<ExtensionResult> CatalogResults(string query, bool usesComputer) =>
        [.. IntegrationCatalog.All
            .Where(c => (usesComputer || c.Transport != IntegrationCatalog.Stdio)
                && (c.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || c.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || c.Description.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .Select(c => new ExtensionResult(
                c.Name, Cut(c.Description), "catalog",
                InstallMcpServerDefinition.Value.Name,
                new JObject { ["catalog_id"] = c.Id }))];

    private async Task<(List<ExtensionResult> Results, List<string> Failed)> RegistryAsync(string query, bool usesComputer, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(mcp.RegistryUrl)
            || !Uri.TryCreate(mcp.RegistryUrl.Trim(), UriKind.Absolute, out var baseUri)
            || baseUri.Scheme is not ("http" or "https"))
        {
            return (string.IsNullOrWhiteSpace(mcp.RegistryUrl) ? ([], []) : ([], ["MCP Registry"]));
        }

        try
        {
            var url = baseUri.ToString().TrimEnd('/') + $"/v0.1/servers?search={Uri.EscapeDataString(query)}&version=latest&limit=10";
            var document = JObject.Parse(await GetJsonAsync(url, ct));
            if (document["servers"] is not JArray servers)
            {
                return ([], []);
            }

            var results = new List<ExtensionResult>();
            foreach (var entry in servers.Take(10))
            {
                if (entry is not JObject item || item["server"] is not JObject server)
                {
                    continue;
                }

                var name = Text(server["name"]) is { } registryName ? RegistryName(registryName) : null;
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                var description = Cut(Text(server["description"]) ?? "");
                var source = Text(server["repository"] is JObject repository ? repository["url"] : null) is { Length: > 0 } urlText ? urlText : "registry";
                if (server["remotes"] is JArray remotes)
                {
                    foreach (var remote in remotes)
                    {
                        if (remote is not JObject remoteObject || Text(remoteObject["type"]) != "streamable-http")
                        {
                            continue;
                        }

                        var remoteUrl = Text(remoteObject["url"]);
                        if (remoteUrl is null || !remoteUrl.StartsWith("https://", StringComparison.Ordinal) || remoteUrl.Contains('{'))
                        {
                            continue;
                        }

                        results.Add(new ExtensionResult(
                            name, description, source,
                            InstallMcpServerDefinition.Value.Name,
                            new JObject { ["name"] = name, ["url"] = remoteUrl },
                            RequiredHeaders: RequiredNames(remoteObject["headers"], "name")));
                    }
                }

                // A package result has a command, and the install refuses it for a bot without a computer.
                if (usesComputer && server["packages"] is JArray packages)
                {
                    foreach (var package in packages)
                    {
                        if (package is not JObject packageObject)
                        {
                            continue;
                        }

                        var registryType = Text(packageObject["registryType"]);
                        var transport = Text(packageObject["transport"] is JObject transportObject ? transportObject["type"] : null);
                        var identifier = Text(packageObject["identifier"]);
                        var version = Text(packageObject["version"]);
                        if (registryType is not ("npm" or "pypi") || transport != "stdio"
                            || identifier is null || version is null
                            || !Identifier().IsMatch(identifier) || !Identifier().IsMatch(version))
                        {
                            continue;
                        }

                        var (command, args) = registryType == "npm"
                            ? ("npx", new JArray("-y", $"{identifier}@{version}"))
                            : ("uvx", new JArray($"{identifier}=={version}"));
                        results.Add(new ExtensionResult(
                            name, description, source,
                            InstallMcpServerDefinition.Value.Name,
                            new JObject { ["name"] = name, ["command"] = command, ["args"] = args },
                            RequiredVariables: RequiredNames(packageObject["environmentVariables"], "name")));
                    }
                }
            }

            return (results, []);
        }
        catch (Exception e) when (IsSourceFailure(e, ct))
        {
            return ([], ["MCP Registry"]);
        }
    }

    private static bool IsSourceFailure(Exception e, CancellationToken ct) =>
        e is HttpRequestException or JsonException or InvalidOperationException
        || e is TaskCanceledException && !ct.IsCancellationRequested;

    private static string RegistryName(string name)
    {
        var shortName = name[(name.LastIndexOf('/') + 1)..];
        return shortName.Length <= MaxName ? shortName : shortName[..MaxName];
    }

    private async Task<(List<ExtensionResult> Results, List<string> Failed)> CatalogSkillsAsync(string query, CancellationToken ct)
    {
        var tasks = SkillCatalog.All.Select(entry => CatalogRepositoryAsync(entry, query, ct)).ToArray();
        var done = await Task.WhenAll(tasks);
        return ([.. done.SelectMany(d => d.Results)], [.. done.SelectMany(d => d.Failed)]);
    }

    private async Task<(List<ExtensionResult> Results, List<string> Failed)> CatalogRepositoryAsync(SkillCatalogEntry entry, string query, CancellationToken ct)
    {
        var failed = new List<string> { $"skill catalog ({entry.Owner}/{entry.Repo})" };
        try
        {
            var baseUrl = github.ApiUrl.TrimEnd('/');
            var commits = JArray.Parse(await GetJsonAsync($"{baseUrl}/repos/{entry.Owner}/{entry.Repo}/commits?per_page=1", ct));
            if (commits.FirstOrDefault() is not JObject first)
            {
                return ([], failed);
            }

            var sha = Text(first["sha"]);
            var treeSha = Text(first["commit"] is JObject commit && commit["tree"] is JObject tree ? tree["sha"] : null);
            if (sha is null || treeSha is null || !FullSha().IsMatch(sha) || !FullSha().IsMatch(treeSha))
            {
                return ([], failed);
            }

            var document = JObject.Parse(await GetJsonAsync($"{baseUrl}/repos/{entry.Owner}/{entry.Repo}/git/trees/{treeSha}?recursive=1", ct));
            if (BoolOf(document["truncated"]) || document["tree"] is not JArray entries)
            {
                return ([], failed);
            }

            var files = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var entryObject in entries.OfType<JObject>())
            {
                if (Text(entryObject["type"]) == "blob" && Text(entryObject["mode"]) != "120000" && Text(entryObject["path"]) is { } path)
                {
                    files.TryAdd(path, 0);
                }
            }

            var results = new List<ExtensionResult>();
            foreach (var folder in GitHubImport.FindSkillFolders(files))
            {
                var folderName = folder.Length == 0 ? entry.Repo : folder.TrimEnd('/').Split('/')[^1];
                if (!folderName.Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var source = folder.Length == 0
                    ? $"https://github.com/{entry.Owner}/{entry.Repo}/tree/{sha}"
                    : $"https://github.com/{entry.Owner}/{entry.Repo}/tree/{sha}/{folder.TrimEnd('/')}";
                results.Add(new ExtensionResult(
                    folderName, "", source,
                    InstallSkillDefinition.Value.Name,
                    new JObject { ["github"] = source }));
            }

            return (results, []);
        }
        catch (Exception e) when (IsSourceFailure(e, ct))
        {
            return ([], failed);
        }
    }

    private async Task<(List<ExtensionResult> Results, List<string> Failed)> GitHubAsync(string query, CancellationToken ct)
    {
        try
        {
            var first = await GitHubSearchAsync($"{Uri.EscapeDataString(query)}+topic:claude-skills", ct);
            if (first.Count > 0)
            {
                return (first, []);
            }

            return (await GitHubSearchAsync($"{Uri.EscapeDataString(query)}+skill+in:name,description", ct), []);
        }
        catch (Exception e) when (IsSourceFailure(e, ct))
        {
            return ([], ["GitHub"]);
        }
    }

    private async Task<List<ExtensionResult>> GitHubSearchAsync(string queryValue, CancellationToken ct)
    {
        var url = $"{github.ApiUrl.TrimEnd('/')}/search/repositories?q={queryValue}&per_page=5";
        var document = JObject.Parse(await GetJsonAsync(url, ct));
        if (document["items"] is not JArray items)
        {
            return [];
        }

        var results = new List<ExtensionResult>();
        foreach (var item in items)
        {
            if (item is not JObject itemObject || Text(itemObject["full_name"]) is not { Length: > 0 } fullName)
            {
                continue;
            }

            results.Add(new ExtensionResult(
                fullName, Cut(Text(itemObject["description"]) ?? ""), fullName,
                InstallSkillDefinition.Value.Name,
                new JObject { ["github"] = fullName },
                Stars: IntOf(itemObject["stargazers_count"])));
        }

        return results;
    }

    private async Task<string> GetJsonAsync(string url, CancellationToken ct)
    {
        var options = new WebToolOptions
        {
            AllowPrivateNetworks = web.AllowPrivateNetworks,
            Timeout = TimeSpan.FromSeconds(8),
            MaxBytes = MaxBytes,
        };
        using var http = WebFetchTool.CreatePublicClient(options, "Autobots/1.0 (+find_extensions)", followRedirects: false);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"The public source answered with status {(int)response.StatusCode}.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var content = new MemoryStream();
        var buffer = new byte[81_920];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, ct);
            if (read == 0)
            {
                break;
            }

            content.Write(buffer, 0, read);
            if (content.Length > MaxBytes)
            {
                throw new InvalidOperationException("The public source answer is too large.");
            }
        }

        return Encoding.UTF8.GetString(content.ToArray());
    }

    private static List<string> RequiredNames(JToken? token, string nameField)
    {
        if (token is not JArray entries)
        {
            return [];
        }

        var names = new List<string>();
        foreach (var entry in entries)
        {
            if (entry is JObject item && BoolOf(item["isRequired"]) && Text(item[nameField]) is { Length: > 0 } name)
            {
                names.Add(name);
            }
        }

        return names;
    }

    private static string? Text(JToken? token) => token is JValue value && value.Type == JTokenType.String ? value.Value as string : null;

    private static bool BoolOf(JToken? token) => token is JValue value && value.Type == JTokenType.Boolean && value.Value is true;

    private static int? IntOf(JToken? token) =>
        token is JValue { Type: JTokenType.Integer } value && value.Value is long count ? (int?)count : null;

    private static string Cut(string text) => text.Length <= MaxDescription ? text : text[..MaxDescription];
}
