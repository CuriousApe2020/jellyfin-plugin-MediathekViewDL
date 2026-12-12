using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using MediathekView.Api.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// Works out the day an episode was first broadcast - the same for every rerun of it, whatever
/// number or title the broadcaster gives the rerun.
/// </summary>
public static partial class BroadcastDate
{
    private static readonly Dictionary<string, int> _months = new(StringComparer.OrdinalIgnoreCase)
    {
        ["januar"] = 1, ["jänner"] = 1, ["februar"] = 2, ["märz"] = 3, ["maerz"] = 3, ["april"] = 4,
        ["mai"] = 5, ["juni"] = 6, ["juli"] = 7, ["august"] = 8, ["september"] = 9, ["oktober"] = 10,
        ["november"] = 11, ["dezember"] = 12
    };

    /// <summary>
    /// Gets the original broadcast day of an item: the first of <see cref="CandidatesOf"/>.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <returns>The broadcast day.</returns>
    public static DateOnly OfItem(ResultItemDto item) => CandidatesOf(item)[0];

    /// <summary>
    /// Gets the days an item may have been first broadcast on, most reliable first: the date in
    /// its video address (ZDF: ".../230117_1505_sendung_bfr/..." - the file of the first broadcast,
    /// reused for every rerun), then a date in its title ("… vom 20. April 2024" - for ZDF reruns
    /// often the day of a rerun, not of the first broadcast). Only when neither names a day, the
    /// day MediathekView lists the item under.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <returns>One or more days, never empty.</returns>
    public static IReadOnlyList<DateOnly> CandidatesOf(ResultItemDto item)
    {
        var days = new List<DateOnly>();
        foreach (var video in item.VideoUrls)
        {
            if (FromVideoUrl(video.Url) is DateOnly fromUrl && !days.Contains(fromUrl))
            {
                days.Add(fromUrl);
            }
        }

        if (FromText(item.Title) is DateOnly fromTitle && !days.Contains(fromTitle))
        {
            days.Add(fromTitle);
        }

        if (days.Count == 0)
        {
            days.Add(EpisodeAirDate.ToGermanDate(item.Timestamp.UtcDateTime));
        }

        return days;
    }

    /// <summary>
    /// Reads a German date such as "17. Oktober 2024" or "17.10.2024" from a text.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns>The date, or null.</returns>
    public static DateOnly? FromText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        // Every match, not only the first: in "3. Liga 2024 vom 5. Mai 2024" the first names no month.
        foreach (Match named in NamedMonthDate().Matches(text))
        {
            if (_months.TryGetValue(named.Groups["month"].Value, out var month)
                && Create(named.Groups["year"].Value, month, named.Groups["day"].Value) is DateOnly date)
            {
                return date;
            }
        }

        var numeric = NumericDate().Match(text);
        return numeric.Success
            ? Create(numeric.Groups["year"].Value, int.Parse(numeric.Groups["month"].Value, CultureInfo.InvariantCulture), numeric.Groups["day"].Value)
            : null;
    }

    /// <summary>
    /// Reads the broadcast day from a video address that carries it as "yyMMdd_HHmm_", as ZDF's do
    /// (".../zdf/24/10/241017_1505_sendung_bfr/...").
    /// </summary>
    /// <param name="url">The video address.</param>
    /// <returns>The date, or null.</returns>
    public static DateOnly? FromVideoUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        var match = UrlDate().Match(url);
        return match.Success
            ? Create("20" + match.Groups["year"].Value, int.Parse(match.Groups["month"].Value, CultureInfo.InvariantCulture), match.Groups["day"].Value)
            : null;
    }

    private static DateOnly? Create(string year, int month, string day)
    {
        if (!int.TryParse(year, NumberStyles.None, CultureInfo.InvariantCulture, out var y)
            || !int.TryParse(day, NumberStyles.None, CultureInfo.InvariantCulture, out var d)
            || y < 1950 || y > 2100 || month < 1 || month > 12 || d < 1 || d > DateTime.DaysInMonth(y, month))
        {
            return null;
        }

        return new DateOnly(y, month, d);
    }

    [GeneratedRegex(@"(?<!\d)(?<day>\d{1,2})\.\s*(?<month>[A-Za-zÄÖÜäöü]+)\s+(?<year>\d{4})(?!\d)", RegexOptions.None, 1000)]
    private static partial Regex NamedMonthDate();

    [GeneratedRegex(@"(?<!\d)(?<day>\d{1,2})\.(?<month>\d{1,2})\.(?<year>\d{4})(?!\d)", RegexOptions.None, 1000)]
    private static partial Regex NumericDate();

    [GeneratedRegex(@"/(?<year>\d{2})(?<month>\d{2})(?<day>\d{2})_\d{4}_", RegexOptions.None, 1000)]
    private static partial Regex UrlDate();
}
