using Cronos;

namespace Autobots.Agent.Routines;

/// <summary>Cron rules of a routine. A cron expression has five fields and uses the time zone of the account.</summary>
public static class RoutineSchedule
{
    public static bool TryParse(string? cron, out CronExpression expression)
    {
        expression = null!;
        if (string.IsNullOrWhiteSpace(cron))
        {
            return false;
        }

        try
        {
            expression = CronExpression.Parse(cron.Trim(), CronFormat.Standard);
            return true;
        }
        catch (CronFormatException)
        {
            return false;
        }
    }

    /// <summary>The first time after <paramref name="after"/> that the expression matches. Null when it never matches again.</summary>
    public static DateTimeOffset? Next(string cron, string? timeZoneId, DateTimeOffset after) =>
        CronExpression.Parse(cron, CronFormat.Standard).GetNextOccurrence(after, Zone(timeZoneId));

    /// <summary>An unknown zone name falls back to UTC, so a bad value in an account cannot stop a routine.</summary>
    public static TimeZoneInfo Zone(string? timeZoneId)
    {
        if (!string.IsNullOrWhiteSpace(timeZoneId) && TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId, out var zone))
        {
            return zone;
        }

        return TimeZoneInfo.Utc;
    }
}
