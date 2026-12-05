using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Sync;

/// <summary>
/// Measures how an audio track of another language is shifted against the video's own audio, by sound alone.
/// </summary>
public interface IAudioTrackSync
{
    /// <summary>
    /// Compares the sound of <paramref name="trackPath"/> with the first audio track of <paramref name="videoPath"/>.
    /// </summary>
    /// <param name="videoPath">The video, its first audio track the reference.</param>
    /// <param name="trackPath">The audio track file of another language.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>Constant with the offset when it is clear; unknown otherwise (sound alone never proves a different edit).</returns>
    Task<SyncVerdict> MeasureAsync(string videoPath, string trackPath, CancellationToken cancellationToken);
}
