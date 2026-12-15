using System;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Metadata;

/// <summary>
/// Stores the broadcaster's preview image of an item next to its video, where Jellyfin picks it up
/// as the episode image ("&lt;video name&gt;-thumb.jpg").
/// </summary>
public interface IThumbnailService
{
    /// <summary>
    /// Downloads the preview image named on the item's Mediathek page and stores it next to the
    /// video, unless an image is already there. Never throws for lookup or download failures.
    /// </summary>
    /// <param name="request">What to fetch and where it belongs.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>True if an image was stored.</returns>
    Task<bool> SaveThumbnailAsync(ThumbnailRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Reads the address of the preview image named on an item's Mediathek page, without downloading
    /// the image. Never throws for lookup failures.
    /// </summary>
    /// <param name="websiteUrl">The item's page on the broadcaster's website.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The image address, or null when the page names none or cannot be read.</returns>
    Task<Uri?> FindImageAsync(string? websiteUrl, CancellationToken cancellationToken);
}
