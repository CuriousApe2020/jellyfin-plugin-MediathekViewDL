using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;

/// <summary>
/// Reads every subtitle track ARD offers for an item, with its language and kind.
/// </summary>
public interface IArdSubtitleTrackReader
{
    /// <summary>
    /// Lists the subtitle tracks of an ARD Mediathek item.
    /// </summary>
    /// <param name="itemWebsiteUrl">The item's ardmediathek.de page; any other URL yields no tracks.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The tracks with a known language; empty when there are none or ARD could not be asked.</returns>
    Task<IReadOnlyList<ArdSubtitleTrack>> GetSubtitleTracksAsync(string? itemWebsiteUrl, CancellationToken cancellationToken);
}
