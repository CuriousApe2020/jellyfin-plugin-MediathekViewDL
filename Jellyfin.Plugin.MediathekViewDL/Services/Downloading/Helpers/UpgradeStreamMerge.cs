using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Helpers;

/// <summary>
/// Decides which streams of the old file a quality upgrade has to carry over into the new one.
/// </summary>
/// <remarks>
/// The new download brings video, its audio and possibly a subtitle. From the old file come:
/// <list type="bullet">
/// <item>every subtitle and attachment (fonts of styled subtitles) - whatever was in the library stays;</item>
/// <item>every audio track in a language the new download does not have - e.g. one added to the
/// file by hand. A track in the same language is the old, worse copy of the new one and is dropped;
/// an untagged one cannot be told apart from it and is dropped too.</item>
/// </list>
/// A subtitle of the new download is kept unless the old file already has one in that language,
/// so a library that already had German subtitles does not end up with two.
/// </remarks>
public static class UpgradeStreamMerge
{
    // Matroska files written by other tools often carry the bibliographic form ("ger"), the plugin
    // writes the terminological one ("deu"). Compared as-is, an old "ger" track looked like another
    // language than the new "deu" one and was kept as a second German track.
    private static readonly Dictionary<string, string> _bibliographicToTerminological = new(StringComparer.OrdinalIgnoreCase)
    {
        ["alb"] = "sqi", ["arm"] = "hye", ["baq"] = "eus", ["bur"] = "mya", ["chi"] = "zho",
        ["cze"] = "ces", ["dut"] = "nld", ["fre"] = "fra", ["geo"] = "kat", ["ger"] = "deu",
        ["gre"] = "ell", ["ice"] = "isl", ["mac"] = "mkd", ["mao"] = "mri", ["may"] = "msa",
        ["per"] = "fas", ["rum"] = "ron", ["slo"] = "slk", ["tib"] = "bod", ["wel"] = "cym",
    };

    /// <summary>
    /// The ffprobe arguments whose output <see cref="Parse"/> reads.
    /// </summary>
    /// <param name="path">The file to list.</param>
    /// <returns>The arguments.</returns>
    public static string[] ProbeArguments(string path) =>
    [
        "-v", "error",
        "-show_entries", "stream=index,codec_type:stream_tags=language",
        "-of", "csv=p=0",
        path
    ];

    /// <summary>
    /// Reads ffprobe's CSV listing ("1,audio,deu").
    /// </summary>
    /// <param name="output">The ffprobe output.</param>
    /// <returns>The streams.</returns>
    public static IReadOnlyList<ProbedTrack> Parse(string output)
    {
        var streams = new List<ProbedTrack>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(',');
            if (parts.Length >= 2 && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var index))
            {
                streams.Add(new ProbedTrack(index, parts[1], parts.Length > 2 ? Normalize(parts[2]) : null));
            }
        }

        return streams;
    }

    /// <summary>
    /// Builds the ffmpeg arguments that merge the new download with what the old file has to keep.
    /// </summary>
    /// <param name="newStreams">The streams of the new download.</param>
    /// <param name="oldStreams">The streams of the old file.</param>
    /// <param name="newPath">The new download.</param>
    /// <param name="oldPath">The old file.</param>
    /// <param name="outputPath">The merged file to write.</param>
    /// <returns>The arguments, or null when the old file has nothing to keep and the download can be used as it is.</returns>
    public static string[]? BuildArguments(
        IReadOnlyList<ProbedTrack> newStreams,
        IReadOnlyList<ProbedTrack> oldStreams,
        string newPath,
        string oldPath,
        string outputPath)
    {
        var newAudioLanguages = Languages(newStreams, "audio");
        var oldSubtitleLanguages = Languages(oldStreams, "subtitle");

        // Audio the plugin built in (another language version, an audio description) always stays,
        // even in a language the new download has: a German audio description is not the German track.
        var keepOld = oldStreams
            .Where(s => s.Type is "subtitle" or "attachment"
                || (s.Type == "audio" && (s.IsPluginTrack || (s.Language is not null && !newAudioLanguages.Contains(s.Language)))))
            .ToList();
        if (keepOld.Count == 0)
        {
            return null;
        }

        var keepNew = newStreams
            .Where(s => s.Type is "video" or "audio"
                || (s.Type == "subtitle" && !oldSubtitleLanguages.Contains(s.Language ?? "und")))
            .ToList();

        // Grouped by kind across both files - video, audio, subtitles, attachments - with the new
        // download first in each group, so its audio stays the first (default) audio track.
        var mapped = keepNew.Select(t => (Input: 0, Track: t))
            .Concat(keepOld.Select(t => (Input: 1, Track: t)))
            .OrderBy(m => Rank(m.Track.Type))
            .ThenBy(m => m.Input)
            .ThenBy(m => m.Track.Index);

        var args = new List<string> { "-y", "-i", newPath, "-i", oldPath };
        foreach (var (input, track) in mapped)
        {
            args.Add("-map");
            args.Add(input.ToString(CultureInfo.InvariantCulture) + ":" + track.Index.ToString(CultureInfo.InvariantCulture));
        }

        args.AddRange(["-map_metadata", "0", "-c", "copy", outputPath]);
        return args.ToArray();
    }

    private static string? Normalize(string language)
    {
        var normalized = LanguageCodes.Normalize(language);
        return normalized is not null && _bibliographicToTerminological.TryGetValue(normalized, out var terminological)
            ? terminological
            : normalized;
    }

    private static int Rank(string type) => type switch
    {
        "video" => 0,
        "audio" => 1,
        "subtitle" => 2,
        _ => 3,
    };

    private static HashSet<string> Languages(IEnumerable<ProbedTrack> streams, string type) =>
        streams.Where(s => s.Type == type).Select(s => s.Language ?? "und").ToHashSet(StringComparer.OrdinalIgnoreCase);
}
