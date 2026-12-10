using System;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// Numbers an episode by its broadcast day: season = calendar year, episode = week of that year.
/// </summary>
/// <remarks>
/// For weekly shows whose titles carry no numbering (e.g. "Kunst + Krempel" on BR). Week 1 is the
/// week (Monday to Sunday) that contains 1 January, so every week belongs to the calendar year of
/// the broadcast day and the season always equals that year - unlike ISO weeks, where early January
/// can fall into week 52/53 of the previous year. For 2026 this gives TheTVDB's numbering:
/// 03.01.2026 = S2026E01, 04.04.2026 = S2026E14, 28.11.2026 = S2026E48.
/// </remarks>
public static class AirDateEpisodeNumber
{
    /// <summary>
    /// Works out season and episode from a broadcast day (German local date).
    /// </summary>
    /// <param name="airDay">The broadcast day.</param>
    /// <returns>Season (the year) and episode (the week of the year, starting at 1).</returns>
    public static (int Season, int Episode) FromAirDay(DateOnly airDay)
    {
        var newYear = new DateOnly(airDay.Year, 1, 1);

        // Monday of the week that contains 1 January (DayOfWeek: Sunday = 0, Monday = 1).
        var daysSinceMonday = ((int)newYear.DayOfWeek + 6) % 7;
        var firstWeekStart = newYear.AddDays(-daysSinceMonday);

        var week = ((airDay.DayNumber - firstWeekStart.DayNumber) / 7) + 1;
        return (airDay.Year, week);
    }
}
