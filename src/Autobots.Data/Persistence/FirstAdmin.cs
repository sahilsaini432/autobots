using Microsoft.EntityFrameworkCore;

namespace Autobots.Data.Persistence;

/// <summary>Makes sure that an install with accounts has an admin.</summary>
public static class FirstAdmin
{
    /// <summary>
    /// Makes the oldest account an admin when no account is an admin. The advisory lock lets one transaction at a time
    /// check, so two sign-ups at the same time cannot both become the first admin.
    /// </summary>
    public static Task ClaimAsync(AutobotsDbContext db, CancellationToken cancellationToken) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async ct =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtext('autobots:first-admin'))", ct);
            await db.Database.ExecuteSqlAsync(
                $"""
                UPDATE accounts SET is_admin = true
                WHERE id = (SELECT id FROM accounts ORDER BY created_at, id LIMIT 1)
                AND NOT EXISTS (SELECT 1 FROM accounts WHERE is_admin)
                """,
                ct);
            await transaction.CommitAsync(ct);
        }, cancellationToken);
}
