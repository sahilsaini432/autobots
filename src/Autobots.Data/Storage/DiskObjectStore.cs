namespace Autobots.Data.Storage;

/// <summary>Keeps files in a folder on disk. A key becomes a path under the folder, and a key cannot leave it.</summary>
public sealed class DiskObjectStore(string root) : IObjectStore
{
    private readonly string _root = Path.GetFullPath(root);

    public async Task PutAsync(string key, Stream content, CancellationToken cancellationToken)
    {
        var path = PathOf(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Write a temporary file and move it, so a reader never sees half a file.
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var file = File.Create(temporary))
            {
                await content.CopyToAsync(file, cancellationToken);
            }

            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public Task<Stream?> OpenAsync(string key, CancellationToken cancellationToken)
    {
        var path = PathOf(key);
        return Task.FromResult<Stream?>(File.Exists(path) ? File.OpenRead(path) : null);
    }

    public Task DeleteAsync(string key, CancellationToken cancellationToken)
    {
        File.Delete(PathOf(key));
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<string>> ListAsync(string prefix, CancellationToken cancellationToken)
    {
        var folder = FolderOf(prefix);
        if (!Directory.Exists(folder))
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }

        var keys = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith(".tmp", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(_root, f).Replace('\\', '/'))
            .Where(k => k.StartsWith(prefix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToList();
        return Task.FromResult<IReadOnlyList<string>>(keys);
    }

    public Task DeletePrefixAsync(string prefix, CancellationToken cancellationToken)
    {
        var folder = FolderOf(prefix);
        if (prefix.EndsWith('/') && Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
            return Task.CompletedTask;
        }

        return DeleteEachAsync(prefix, cancellationToken);
    }

    private async Task DeleteEachAsync(string prefix, CancellationToken cancellationToken)
    {
        foreach (var key in await ListAsync(prefix, cancellationToken))
        {
            File.Delete(PathOf(key));
        }
    }

    /// <summary>The folder that holds the keys of the prefix: the prefix up to its last <c>/</c>.</summary>
    private string FolderOf(string prefix)
    {
        var slash = prefix.LastIndexOf('/');
        return slash < 0 ? _root : PathOf(prefix[..slash]);
    }

    private string PathOf(string key)
    {
        if (string.IsNullOrEmpty(key) || key.Split('/').Any(part => part is "" or "." or ".."))
        {
            throw new ArgumentException($"The storage key {key} is not valid.", nameof(key));
        }

        var path = Path.GetFullPath(Path.Combine(_root, key));
        return path.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? path
            : throw new ArgumentException($"The storage key {key} leaves the storage folder.", nameof(key));
    }
}
