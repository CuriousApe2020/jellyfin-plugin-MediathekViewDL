using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using MediathekView.Api.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;

/// <summary>
/// Decides which already downloaded items should be replaced by a better quality.
/// </summary>
public interface IQualityUpgradeService
{
    /// <summary>
    /// Builds the jobs that replace downloaded episodes with a better quality, if the subscription
    /// allows it and a better version is reachable.
    /// </summary>
    /// <param name="subscription">The subscription the items were downloaded for; its settings apply to anything fetched again.</param>
    /// <param name="downloadedItems">The search results of this run that are already in the subscription's download history.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The upgrade jobs; empty when there is nothing to upgrade.</returns>
    Task<IReadOnlyList<DownloadJob>> BuildUpgradeJobsAsync(Subscription subscription, IReadOnlyList<ResultItemDto> downloadedItems, CancellationToken cancellationToken);
}
