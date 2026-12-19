namespace Autobots.Data.Storage;

/// <summary>
/// Keeps files by key, for example <c>pages/&lt;id&gt;/pictures/chart.webp</c>. A key uses <c>/</c> between its parts.
/// The disk provider keeps them under <c>DATA_DIR</c>; an object storage provider can keep them in a bucket.
/// </summary>
public interface IObjectStore
{
    /// <summary>Writes the file. A file with the same key is replaced.</summary>
    Task PutAsync(string key, Stream content, CancellationToken cancellationToken);

    /// <summary>Opens the file for read, or returns null when it does not exist.</summary>
    Task<Stream?> OpenAsync(string key, CancellationToken cancellationToken);

    /// <summary>Deletes the file. A missing file is not an error.</summary>
    Task DeleteAsync(string key, CancellationToken cancellationToken);

    /// <summary>The keys that start with the prefix.</summary>
    Task<IReadOnlyList<string>> ListAsync(string prefix, CancellationToken cancellationToken);

    /// <summary>Deletes every file whose key starts with the prefix.</summary>
    Task DeletePrefixAsync(string prefix, CancellationToken cancellationToken);
}
