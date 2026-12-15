using Microsoft.EntityFrameworkCore;

namespace Autobots.Data.Persistence;

/// <summary>The names of the signal topics. A topic names what changed. It never carries content.</summary>
public static class ChatTopics
{
    /// <summary>The messages of one thread changed.</summary>
    public static string Thread(Guid threadId) => $"thread:{threadId:D}";

    /// <summary>The thread list of one account in one space changed.</summary>
    public static string Threads(Guid spaceId, Guid accountId) => $"threads:{spaceId:D}:{accountId:D}";
}

/// <summary>Sends a signal to every api instance. Call it after the write commits.</summary>
public interface ISignalPublisher
{
    Task PublishAsync(string topic, CancellationToken cancellationToken);
}

/// <summary>Publishes a signal with Postgres <c>NOTIFY</c>. Each api instance listens and forwards it to its own clients.</summary>
public sealed class PostgresSignalPublisher(AutobotsDbContext db) : ISignalPublisher
{
    public const string Channel = "autobots_signals";

    public async Task PublishAsync(string topic, CancellationToken cancellationToken) =>
        await db.Database.ExecuteSqlAsync($"SELECT pg_notify({Channel}, {topic})", cancellationToken);
}
