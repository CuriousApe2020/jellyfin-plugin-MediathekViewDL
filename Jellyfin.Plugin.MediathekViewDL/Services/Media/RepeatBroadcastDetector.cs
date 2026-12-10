using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// Recognizes repeats of weekly shows that are numbered by broadcast day (see
/// <see cref="AirDateEpisodeNumber"/>): the broadcaster lists them like a new episode, with a new id
/// and no marker, e.g. "Flohmarktfund · Silberbesteck und mehr" first shown on 13.12.2025 and
/// again on Sunday 08.02.2026. Numbered by its own day a repeat would become a second episode.
/// </summary>
/// <remarks>
/// Titles are compared by letters and digits only, case-insensitively, so the sanitized file name
/// ("_Ungeliebte Teufelchen_ · Gemälde und mehr") and the broadcaster's title ("„Ungeliebte
/// Teufelchen“ · Gemälde und mehr") match. A file in the same episode slot (same SxxEyy) is no
/// repeat: that is the same broadcast, e.g. another language version.
/// </remarks>
public static partial class RepeatBroadcastDetector
{
    private static readonly HashSet<string> _videoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".m4v", ".ts", ".webm", ".avi", ".mov", ".strm"
    };

    /// <summary>
    /// Reduces a title to its lowercase letters and digits.
    /// </summary>
    /// <param name="title">The title.</param>
    /// <returns>The comparison key; empty when the title has no letters or digits.</returns>
    public static string NormalizeTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(title.Length);
        foreach (var c in title.Normalize(NormalizationForm.FormC))
        {
            if (char.IsLetterOrDigit(c))
            {
                builder.Append(char.ToLowerInvariant(c));
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// Reads season, episode and title key from an episode file name written by the plugin, e.g.
    /// "S2026E14 - Ungeliebte Teufelchen · Gemälde und mehr - 2026-04-04".
    /// </summary>
    /// <param name="fileNameWithoutExtension">The file name without extension.</param>
    /// <param name="fileNameSuffix">The subscription's "Zusatz am Dateinamen", removed when present.</param>
    /// <param name="season">The season.</param>
    /// <param name="episode">The episode.</param>
    /// <param name="titleKey">The normalized title.</param>
    /// <returns>True when the name starts with SxxEyy and has a title.</returns>
    public static bool TryParseEpisodeFileName(string fileNameWithoutExtension, string? fileNameSuffix, out int season, out int episode, out string titleKey)
    {
        season = 0;
        episode = 0;
        titleKey = string.Empty;

        var match = EpisodeFileName().Match(fileNameWithoutExtension);
        if (!match.Success)
        {
            return false;
        }

        var title = match.Groups["title"].Value;

        // Markers the file name builder appends: [AD], [GS], quality versions (" - 1080p").
        title = TrailingMarker().Replace(title, string.Empty);

        // "Zusatz am Dateinamen" comes after the date the subscription may append.
        var suffix = fileNameSuffix?.Trim();
        if (!string.IsNullOrEmpty(suffix) && title.Length > suffix.Length && title.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            title = title[..^suffix.Length];
        }

        // Date and time the subscription may append (" - 2026-04-04", " - 2026-04-04 19-30").
        title = TrailingDate().Replace(title.TrimEnd(), string.Empty);

        var key = NormalizeTitle(title);

        if (key.Length == 0)
        {
            return false;
        }

        season = int.Parse(match.Groups["season"].Value, CultureInfo.InvariantCulture);
        episode = int.Parse(match.Groups["episode"].Value, CultureInfo.InvariantCulture);
        titleKey = key;
        return true;
    }

    /// <summary>
    /// Collects the episodes on disk below a directory: title key to the episode slots it occupies.
    /// </summary>
    /// <param name="directory">The subscription's base directory.</param>
    /// <param name="fileNameSuffix">The subscription's "Zusatz am Dateinamen".</param>
    /// <returns>The episodes found; empty when the directory does not exist or cannot be read.</returns>
    public static Dictionary<string, HashSet<(int Season, int Episode)>> ScanEpisodes(string? directory, string? fileNameSuffix)
    {
        var result = new Dictionary<string, HashSet<(int Season, int Episode)>>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return result;
        }

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                .Where(f => _videoExtensions.Contains(Path.GetExtension(f)))
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return result;
        }

        foreach (var file in files)
        {
            if (TryParseEpisodeFileName(Path.GetFileNameWithoutExtension(file), fileNameSuffix, out var season, out var episode, out var key))
            {
                if (!result.TryGetValue(key, out var slots))
                {
                    slots = [];
                    result[key] = slots;
                }

                slots.Add((season, episode));
            }
        }

        return result;
    }

    /// <summary>
    /// Tells whether an episode with this title is already on disk in another episode slot.
    /// </summary>
    /// <param name="onDisk">The result of <see cref="ScanEpisodes"/>.</param>
    /// <param name="titleKey">The item's normalized title.</param>
    /// <param name="season">The item's season.</param>
    /// <param name="episode">The item's episode.</param>
    /// <param name="existing">The slot already holding it.</param>
    /// <returns>True when the item is a repeat of an episode on disk.</returns>
    public static bool IsOnDiskElsewhere(
        IReadOnlyDictionary<string, HashSet<(int Season, int Episode)>> onDisk,
        string titleKey,
        int season,
        int episode,
        out (int Season, int Episode) existing)
    {
        existing = default;
        if (titleKey.Length == 0 || !onDisk.TryGetValue(titleKey, out var slots) || slots.Contains((season, episode)))
        {
            return false;
        }

        existing = slots.OrderBy(s => s.Season).ThenBy(s => s.Episode).First();
        return true;
    }

    [GeneratedRegex(@"^S(?<season>\d{1,4})E(?<episode>\d{1,4})\s*-\s*(?<title>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex EpisodeFileName();

    [GeneratedRegex(@"(\s*\[[^\]]*\]|\s+-\s+\d{3,4}p)+\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingMarker();

    [GeneratedRegex(@"\s*-\s+\d{4}-\d{2}-\d{2}(\s+\d{2}-\d{2})?\s*-?\s*$")]
    private static partial Regex TrailingDate();
}
