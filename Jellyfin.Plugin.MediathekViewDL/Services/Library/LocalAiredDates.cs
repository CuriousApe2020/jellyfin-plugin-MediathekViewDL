using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Library;

/// <summary>
/// The broadcast days of the episodes already in a directory: from each NFO's &lt;aired&gt; (or
/// &lt;premiered&gt;), otherwise from a date in its title or file name.
/// </summary>
public class LocalAiredDates
{
    private static readonly string[] _mediaExtensions = [".mkv", ".mp4", ".strm", ".avi", ".ts", ".m4v", ".webm"];

    private readonly Dictionary<DateOnly, string> _byDate = new();
    private readonly Dictionary<string, DateOnly> _byVideo = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    /// <summary>
    /// Scans a directory (recursively) for the broadcast days of the episodes in it.
    /// </summary>
    /// <param name="directory">The directory.</param>
    /// <returns>The days found; empty if the directory does not exist.</returns>
    public static LocalAiredDates Scan(string? directory)
    {
        var result = new LocalAiredDates();
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return result;
        }

        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        var files = Directory.EnumerateFiles(directory, "*", options).ToList();
        var videos = files
            .Where(f => _mediaExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .ToList();

        // The video an NFO belongs to, so a duplicate points at the file itself rather than at a
        // base name without extension (it ends up as the download path in the history).
        var videoByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var video in videos)
        {
            videoByKey.TryAdd(BaseKey(video), video);
        }

        var withNfo = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var nfo in files.Where(f => f.EndsWith(".nfo", StringComparison.OrdinalIgnoreCase)))
        {
            var date = FromNfo(nfo);
            if (date.HasValue)
            {
                var key = BaseKey(nfo);
                withNfo.Add(key);
                result.Add(date.Value, videoByKey.GetValueOrDefault(key, key));
            }
        }

        // Videos without a usable NFO: a date in the file name ("… vom 5. Juli 2023").
        foreach (var video in videos)
        {
            if (!withNfo.Contains(BaseKey(video)) && BroadcastDate.FromText(Path.GetFileNameWithoutExtension(video)) is DateOnly date)
            {
                result.Add(date, video);
            }
        }

        return result;
    }

    /// <summary>
    /// Records an episode's broadcast day.
    /// </summary>
    /// <param name="date">The broadcast day.</param>
    /// <param name="path">The episode's video or NFO path.</param>
    public void Add(DateOnly date, string path)
    {
        var key = BaseKey(path);
        lock (_lock)
        {
            _byDate.TryAdd(date, path);
            _byVideo[key] = date;
        }
    }

    /// <summary>
    /// Finds an episode broadcast on a day.
    /// </summary>
    /// <param name="date">The broadcast day.</param>
    /// <param name="path">The episode's path without extension.</param>
    /// <returns>True if one is there.</returns>
    public bool TryGetByDate(DateOnly date, out string path)
    {
        lock (_lock)
        {
            return _byDate.TryGetValue(date, out path!);
        }
    }

    /// <summary>
    /// Gets the broadcast day of an episode file.
    /// </summary>
    /// <param name="videoPath">The video path.</param>
    /// <param name="date">The broadcast day.</param>
    /// <returns>True if it is known.</returns>
    public bool TryGetDateOf(string videoPath, out DateOnly date)
    {
        lock (_lock)
        {
            return _byVideo.TryGetValue(BaseKey(videoPath), out date);
        }
    }

    private static string BaseKey(string path) => Path.ChangeExtension(path, null);

    private static DateOnly? FromNfo(string nfoPath)
    {
        XElement? root;
        try
        {
            root = XDocument.Load(nfoPath).Root;
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            return BroadcastDate.FromText(Path.GetFileNameWithoutExtension(nfoPath));
        }

        // Only the NFO of an episode or film: "tvshow.nfo" and "season.nfo" carry the premiere of
        // the whole series or season, which is usually also the day episode 1 was broadcast - that
        // episode would count as already on disk.
        if (root is null || root.Name.LocalName is not ("episodedetails" or "movie"))
        {
            return null;
        }

        foreach (var name in new[] { "aired", "premiered" })
        {
            var value = ((string?)root.Element(name))?.Trim();
            if (value is { Length: >= 10 }
                && DateOnly.TryParseExact(value[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                return date;
            }
        }

        return BroadcastDate.FromText((string?)root.Element("title"))
            ?? BroadcastDate.FromText(Path.GetFileNameWithoutExtension(nfoPath))
            ?? FromPluginDateAdded(root);
    }

    /// <summary>
    /// Episodes downloaded before the plugin wrote "aired" still carry the broadcast time in
    /// "dateadded" (UTC, as MediathekView lists it) - but only in NFOs the plugin wrote; anywhere
    /// else it is the day the file came into the library.
    /// </summary>
    private static DateOnly? FromPluginDateAdded(XElement root)
    {
        var fromPlugin = root.Element("mediathekviewid") is not null
            || root.Elements("uniqueid").Any(u => string.Equals((string?)u.Attribute("type"), "MediathekView", StringComparison.OrdinalIgnoreCase));
        var value = ((string?)root.Element("dateadded"))?.Trim();
        return fromPlugin
            && DateTime.TryParseExact(value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var added)
            ? EpisodeAirDate.ToGermanDate(added)
            : null;
    }
}
