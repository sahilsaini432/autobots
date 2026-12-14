using Autobots.Auth;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Api.Chats;

public sealed record AttachmentDto(string Id, string FileName, string ContentType, long SizeBytes);

/// <summary>Keeps attachment files under <c>DATA_DIR/attachments</c>. The database row holds the name, type and size.</summary>
internal sealed partial class AttachmentStore(IConfiguration configuration, AutobotsDbContext db, ILogger<AttachmentStore> logger)
{
    public const long MaxBytes = 25L * 1024 * 1024;
    public const int MaxFileName = 200;

    private string Root => Path.GetFullPath(Path.Combine(
        configuration["DATA_DIR"] ?? throw new InvalidOperationException("DATA_DIR is not set."), "attachments"));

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
        var path = PathOf(attachment.StorageKey);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            await using (var file = File.Create(path))
            {
                await content.CopyToAsync(file, ct);
                attachment.SizeBytes = file.Length;
            }

            if (attachment.SizeBytes == 0)
            {
                throw new InvalidRequestException("The file is empty.");
            }

            if (attachment.SizeBytes > MaxBytes)
            {
                throw new InvalidRequestException("The file is larger than 25 MB.");
            }

            db.Attachments.Add(attachment);
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            DeleteQuietly([attachment.StorageKey]);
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
        var path = PathOf(attachment.StorageKey);
        return File.Exists(path)
            ? (attachment, File.OpenRead(path))
            : throw new NotFoundException("This file does not exist.");
    }

    public void DeleteQuietly(IEnumerable<string> storageKeys)
    {
        foreach (var key in storageKeys)
        {
            try
            {
                File.Delete(PathOf(key));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                LogDeleteFailed(logger, key, e);
            }
        }
    }

    private string PathOf(string storageKey) => Path.Combine(Root, storageKey);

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
