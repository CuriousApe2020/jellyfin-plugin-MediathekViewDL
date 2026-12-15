using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;

/// <summary>
/// Looks up other language versions of the German videos a subscription downloaded.
/// </summary>
public interface ILanguageVersionFinder
{
    /// <summary>
    /// Plans a job per German video for which MediathekViewWeb offers a version in a language the
    /// subscription keeps and the video does not have yet. Only when the subscription asks for it.
    /// </summary>
    /// <param name="subscription">The subscription.</param>
    /// <param name="claimed">Files other jobs of this run already work on.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The jobs.</returns>
    Task<IReadOnlyList<DownloadJob>> FindAsync(Subscription subscription, IReadOnlyCollection<string> claimed, CancellationToken cancellationToken);
}
