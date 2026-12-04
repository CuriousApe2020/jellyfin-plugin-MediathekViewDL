using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using MediathekView.Api.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;

/// <summary>
/// Decides whether an already downloaded item should be replaced by a better quality.
/// </summary>
public interface IQualityUpgradeService
{
    /// <summary>
    /// Builds a job that replaces the downloaded video of <paramref name="item"/> with a better
    /// quality, if the subscription allows it and a better, equally long version is reachable.
    /// </summary>
    /// <param name="subscription">The subscription the item was downloaded for.</param>
    /// <param name="item">The search result, which is already in the subscription's download history.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The upgrade job, or null when there is nothing to upgrade.</returns>
    Task<DownloadJob?> TryBuildUpgradeJobAsync(Subscription subscription, ResultItemDto item, CancellationToken cancellationToken);
}
