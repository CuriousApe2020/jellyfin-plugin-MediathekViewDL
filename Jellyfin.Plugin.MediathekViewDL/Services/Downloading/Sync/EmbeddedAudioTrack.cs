using System;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Sync;

/// <summary>
/// Names for audio of other language versions: a track built into the video, or a version of its own.
/// </summary>
public static class EmbeddedAudioTrack
{
    /// <summary>Stream tag naming where a built-in track came from (its source URL).</summary>
    public const string SourceTag = "MVDL_SOURCE";

    /// <summary>Stream tag holding the measured offset of a built-in track, in seconds.</summary>
    public const string OffsetTag = "MVDL_OFFSET";

    /// <summary>
    /// The source noted on a built-in track whose source is not known (synchronised by sound, for a
    /// programme no longer offered). Not a URL, so it never matches a search result.
    /// </summary>
    public const string UnknownSource = "unknown";

    private const string Marker = "#audio:";

    /// <summary>
    /// The path recorded in the download history for a track built into <paramref name="videoPath"/>:
    /// the video's path with the language appended, so it is told apart from the video itself.
    /// </summary>
    /// <param name="videoPath">The video the track was built into.</param>
    /// <param name="languageCode">The track's language (ISO 639-2).</param>
    /// <returns>The history path.</returns>
    public static string HistoryPath(string videoPath, string languageCode) => videoPath + Marker + languageCode;

    /// <summary>
    /// Reads a history path written by <see cref="HistoryPath"/>.
    /// </summary>
    /// <param name="historyPath">The recorded path.</param>
    /// <param name="videoPath">The video holding the track.</param>
    /// <param name="languageCode">The track's language.</param>
    /// <returns>True if the path names a built-in track.</returns>
    public static bool TryParse(string historyPath, out string videoPath, out string languageCode)
    {
        var index = historyPath.LastIndexOf(Marker, StringComparison.Ordinal);
        if (index <= 0)
        {
            videoPath = string.Empty;
            languageCode = string.Empty;
            return false;
        }

        videoPath = historyPath[..index];
        languageCode = historyPath[(index + Marker.Length)..];
        return languageCode.Length > 0;
    }

    /// <summary>
    /// The file for a language version kept as a video of its own next to <paramref name="videoPath"/>:
    /// "Film.mkv" becomes "Film - Englisch.mkv". Jellyfin 12 shows such files as versions of the same
    /// film or episode (the name starts with the film's folder name, or the episode number is the same).
    /// </summary>
    /// <param name="videoPath">The main video.</param>
    /// <param name="languageCode">The version's language (ISO 639-2).</param>
    /// <param name="isAudioDescription">Whether the version is an audio description.</param>
    /// <returns>The path of the version file.</returns>
    public static string LanguageVersionPath(string videoPath, string languageCode, bool isAudioDescription)
    {
        var label = LanguageName(languageCode) + (isAudioDescription ? " (Audiodeskription)" : string.Empty);
        var directory = Path.GetDirectoryName(videoPath) ?? string.Empty;
        return Path.Combine(directory, $"{Path.GetFileNameWithoutExtension(videoPath)} - {label}.mkv");
    }

    /// <summary>
    /// Reads a language version file written by <see cref="LanguageVersionPath"/>: "Film - Englisch.mkv"
    /// next to "Film.mkv".
    /// </summary>
    /// <param name="videoPath">The main video.</param>
    /// <param name="candidatePath">A file next to it.</param>
    /// <param name="languageCode">The version's language.</param>
    /// <param name="isAudioDescription">Whether the version is an audio description.</param>
    /// <returns>True if the file is a language version of the video.</returns>
    public static bool TryParseLanguageVersion(string videoPath, string candidatePath, out string languageCode, out bool isAudioDescription)
    {
        languageCode = string.Empty;
        isAudioDescription = false;
        var prefix = Path.GetFileNameWithoutExtension(videoPath) + " - ";
        var name = Path.GetFileNameWithoutExtension(candidatePath);
        if (!string.Equals(Path.GetExtension(candidatePath), ".mkv", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetDirectoryName(candidatePath), Path.GetDirectoryName(videoPath), StringComparison.Ordinal)
            || !name.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var label = name[prefix.Length..];
        const string AdSuffix = " (Audiodeskription)";
        if (label.EndsWith(AdSuffix, StringComparison.Ordinal))
        {
            isAudioDescription = true;
            label = label[..^AdSuffix.Length];
        }

        var entry = Iso639Languages.Entries.FirstOrDefault(e => e.Names.Count > 0 && string.Equals(e.Names[0], label, StringComparison.Ordinal));
        if (entry is null)
        {
            return false;
        }

        languageCode = entry.ThreeLetterCode;
        return true;
    }

    /// <summary>
    /// The German name of a language for file names ("eng" becomes "Englisch"); the code itself when unknown.
    /// </summary>
    /// <param name="languageCode">The ISO 639-2 code.</param>
    /// <returns>The name.</returns>
    public static string LanguageName(string languageCode)
    {
        var entry = Iso639Languages.Entries.FirstOrDefault(e =>
            string.Equals(e.ThreeLetterCode, languageCode, StringComparison.OrdinalIgnoreCase)
            || string.Equals(e.TwoLetterCode, languageCode, StringComparison.OrdinalIgnoreCase));
        return entry is { Names.Count: > 0 } ? entry.Names[0] : languageCode;
    }
}
