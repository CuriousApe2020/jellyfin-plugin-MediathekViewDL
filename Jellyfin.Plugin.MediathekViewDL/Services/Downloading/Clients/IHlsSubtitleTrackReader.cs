using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;

/// <summary>
/// Reads the subtitle tracks an HLS stream offers next to its video, such as arte's several
/// languages and versions for the hard of hearing.
/// </summary>
public interface IHlsSubtitleTrackReader
{
    /// <summary>
    /// Lists the subtitle tracks of the HLS master playlist at <paramref name="url"/>.
    /// </summary>
    /// <param name="url">The video URL; anything that is not an HLS playlist yields no tracks.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The tracks with a known language; empty when there are none or the playlist could not be read.</returns>
    Task<IReadOnlyList<HlsSubtitleTrack>> GetSubtitleTracksAsync(string url, CancellationToken cancellationToken);

    /// <summary>
    /// Resolves a track's playlist to the single subtitle file it points to.
    /// </summary>
    /// <param name="track">The track to resolve.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>
    /// The URL of the complete WebVTT file, or null when the track is split into several segments
    /// (which would need joining) or could not be read.
    /// </returns>
    Task<string?> ResolveSubtitleFileUrlAsync(HlsSubtitleTrack track, CancellationToken cancellationToken);
}
