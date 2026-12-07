using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Metadata;

/// <summary>
/// Completes an episode's NFO data from an online source before the NFO is written.
/// </summary>
public interface IEpisodeMetadataEnricher
{
    /// <summary>
    /// Completes the NFO data (and stores an episode image next to the video) where configured.
    /// Never throws for lookup failures - the NFO is written either way.
    /// </summary>
    /// <param name="nfo">The NFO data; changed in place.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task.</returns>
    Task EnrichAsync(NfoDTO nfo, CancellationToken cancellationToken);
}
