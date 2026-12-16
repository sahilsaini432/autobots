using Autobots.Auth;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Autobots.Data.Storage;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Api.Chats;

public sealed record AttachmentDto(string Id, string FileName, string ContentType, long SizeBytes);

/// <summary>
/// Keeps attachment files in the object store under <c>attachments/</c>. The database row holds the name, type and size.
/// </summary>
internal sealed partial class AttachmentStore(IObjectStore store, AutobotsDbContext db, ILogger<AttachmentStore> logger)
{
    public const long MaxBytes = 25L * 1024 * 1024;
    public const int MaxFileName = 200;

    public async Task<AttachmentDto> SaveAsync(Guid spaceId, string? fileName, string? contentType, Stream content, CancellationToken ct)
    {
        var attachment = new Attachment
        {
            SpaceId = spaceId,
            FileName = CleanName(fileName),
            ContentType = CleanType(contentType),
            StorageKey = "",
        };
        attachment.StorageKey = $"{spaceId:N}/{attachment.Id:N}";
        // The size is checked before the file reaches the store. One byte more than the limit is enough to refuse it.
        using var buffer = new MemoryStream();
        await CopyAtMostAsync(content, buffer, MaxBytes + 1, ct);
        attachment.SizeBytes = buffer.Length;
        if (attachment.SizeBytes == 0)
        {
            throw new InvalidRequestException("The file is empty.");
        }

        if (attachment.SizeBytes > MaxBytes)
        {
            throw new InvalidRequestException("The file is larger than 25 MB.");
        }

        buffer.Position = 0;
        await store.PutAsync(KeyOf(attachment.StorageKey), buffer, ct);
        try
        {
            db.Attachments.Add(attachment);
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            await DeleteQuietlyAsync([attachment.StorageKey]);
            throw;
        }

        return new AttachmentDto(attachment.Id.ToString(), attachment.FileName, attachment.ContentType, attachment.SizeBytes);
    }

    /// <summary>Opens a file of a message in a thread of this account. A file that no message holds is not readable.</summary>
    public async Task<(Attachment Attachment, Stream Content)> OpenAsync(Guid spaceId, Guid accountId, Guid attachmentId, CancellationToken ct)
    {
        var attachment = await (from a in db.Attachments
                                join m in db.Messages on a.MessageId equals m.Id
                                join t in db.Threads on m.ThreadId equals t.Id
                                where a.Id == attachmentId && a.SpaceId == spaceId && t.AccountId == accountId
                                select a).FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException("This file does not exist.");
        return await store.OpenAsync(KeyOf(attachment.StorageKey), ct) is { } content
            ? (attachment, content)
            : throw new NotFoundException("This file does not exist.");
    }

    public async Task DeleteQuietlyAsync(IEnumerable<string> storageKeys)
    {
        foreach (var key in storageKeys)
        {
            try
            {
                await store.DeleteAsync(KeyOf(key), CancellationToken.None);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                LogDeleteFailed(logger, key, e);
            }
        }
    }

    /// <summary>The row keeps the key without the folder, as the files were laid out before the object store.</summary>
    private static string KeyOf(string storageKey) => "attachments/" + storageKey;

    private static async Task CopyAtMostAsync(Stream source, Stream target, long limit, CancellationToken ct)
    {
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while (total < limit && (read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, limit - total)), ct)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, read), ct);
            total += read;
        }
    }

    private static string CleanName(string? fileName)
    {
        var name = Path.GetFileName((fileName ?? "").Replace('\\', '/')).Trim();
        name = string.Concat(name.Where(c => !char.IsControl(c)));
        if (name.Length == 0)
        {
            return "file";
        }

        return name.Length <= MaxFileName ? name : name[..MaxFileName];
    }

    private static string CleanType(string? contentType)
    {
        var type = (contentType ?? "").Split(';')[0].Trim().ToLowerInvariant();
        return type.Length is > 0 and <= 100 && type.Count(c => c == '/') == 1 && type.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '.' or '+' or '-')
            ? type
            : "application/octet-stream";
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The attachment file {Key} could not be deleted.")]
    private static partial void LogDeleteFailed(ILogger logger, string key, Exception e);
}
