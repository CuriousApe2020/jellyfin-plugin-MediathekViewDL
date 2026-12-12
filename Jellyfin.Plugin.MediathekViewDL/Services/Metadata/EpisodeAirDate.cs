using System;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Metadata;

/// <summary>
/// Works out the German calendar day an episode was broadcast on.
/// </summary>
public static class EpisodeAirDate
{
    private static readonly TimeZoneInfo _germanTime = FindGermanTimeZone();

    /// <summary>
    /// Converts a broadcast time (UTC) to the German calendar day.
    /// </summary>
    /// <param name="airDate">The broadcast time.</param>
    /// <returns>The broadcast day in German local time.</returns>
    public static DateOnly ToGermanDate(DateTime airDate)
    {
        var utc = airDate.Kind == DateTimeKind.Local ? airDate.ToUniversalTime() : DateTime.SpecifyKind(airDate, DateTimeKind.Utc);
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, _germanTime));
    }

    /// <summary>
    /// Converts a broadcast time to German local time: MediathekView's timestamps are UTC.
    /// </summary>
    /// <param name="airDate">The broadcast time.</param>
    /// <returns>The German local time.</returns>
    public static DateTime ToGermanTime(DateTimeOffset airDate)
    {
        return TimeZoneInfo.ConvertTime(airDate, _germanTime).DateTime;
    }

    private static TimeZoneInfo FindGermanTimeZone()
    {
        foreach (var id in new[] { "Europe/Berlin", "W. Europe Standard Time" })
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
            {
                // try the next name
            }
        }

        return TimeZoneInfo.Utc;
    }
}
