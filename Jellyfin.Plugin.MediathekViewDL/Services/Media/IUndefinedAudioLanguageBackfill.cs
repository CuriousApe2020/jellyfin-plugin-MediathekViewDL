using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// Fills in the language of secondary audio files that were stored as "und" before the language was
/// known - e.g. when a subscription first ran with "allow undefined original versions" and an
/// original language was configured only later.
/// </summary>
public interface IUndefinedAudioLanguageBackfill
{
    /// <summary>
    /// Renames every "*.und.mka" below the given directory to the given language and writes that
    /// language into the file itself, without re-encoding.
    /// </summary>
    /// <param name="directory">The directory to walk.</param>
    /// <param name="languageCode">The language to fill in.</param>
    /// <param name="recursive">Whether to include subdirectories - true for a subscription's own
    /// folder, false for the single folder a manual download landed in.</param>
    /// <param name="sourceOfFile">Which search result each file came from (path to item id), from the
    /// download history; null when unknown. A leftover "*.und.mka" next to the same track in the real
    /// language is only removed when both came from the same result.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The number of files that were updated or removed.</returns>
    Task<int> BackfillAsync(string? directory, string? languageCode, bool recursive, IReadOnlyDictionary<string, string>? sourceOfFile, CancellationToken cancellationToken);

    /// <summary>
    /// Fills in the language of the "und" audio track sitting next to one specific video, now that
    /// the language is known - typically because the broadcaster named it on a later run.
    /// </summary>
    /// <param name="videoPath">The video the track sits next to.</param>
    /// <param name="languageCode">The language to fill in.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>True when a track was updated.</returns>
    Task<bool> BackfillEpisodeAsync(string? videoPath, string? languageCode, CancellationToken cancellationToken);

    /// <summary>
    /// Fills in the language of undetermined audio tracks the plugin built into the given videos.
    /// </summary>
    /// <param name="videoPaths">The videos (from the download history).</param>
    /// <param name="languageCode">The language now configured.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>How many videos were updated.</returns>
    Task<int> BackfillEmbeddedAsync(IEnumerable<string> videoPaths, string? languageCode, CancellationToken cancellationToken);
}
