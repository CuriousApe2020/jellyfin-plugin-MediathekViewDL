using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Helpers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using MediathekView.Api.Models;
using MediathekView.Api.Models.ResourceItem;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;

/// <summary>
/// Replaces a downloaded video with a better quality of the same broadcast.
/// </summary>
/// <remarks>
/// Example: on 3 December ZDF's HD file of "Der Mann mit dem goldenen Colt" was gone from one of
/// its servers, so the 808k version (480x270) was downloaded instead. Once the item is in the
/// download history it is never looked at again - this service is the second look.
/// <para>
/// What counts as downloaded comes from the history: the URLs recorded for the item's video file,
/// matched against the item's current video URLs (also across ZDF's two servers). Only when one of
/// those offers a higher quality index is anything probed at all, which keeps the check cheap for the
/// many items that were downloaded in the best quality to begin with. The upgrade then needs:
/// </para>
/// <list type="bullet">
/// <item>the video file still on disk,</item>
/// <item>a better version that is reachable and has a higher resolution than the file, and</item>
/// <item>the same length as the file, within <see cref="MaxDurationDifference"/> - a different
/// length means a different cut, and subtitle files next to the video would no longer match.</item>
/// </list>
/// Only subscriptions that prefer the highest quality are upgraded; one that asks for the lowest
/// first chose the small file on purpose.
/// </remarks>
public class QualityUpgradeService : IQualityUpgradeService
{
    /// <summary>
    /// The largest length difference between the downloaded file and the better version.
    /// </summary>
    public static readonly TimeSpan MaxDurationDifference = TimeSpan.FromSeconds(1);

    private static readonly string[] _videoExtensions = [".mkv", ".mp4", ".webm", ".ts"];

    private readonly IDownloadHistoryRepository _historyRepository;
    private readonly IVideoQualitySelector _qualitySelector;
    private readonly IFFmpegService _ffmpegService;
    private readonly QualityUpgradeRejections _rejections;
    private readonly ILogger<QualityUpgradeService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="QualityUpgradeService"/> class.
    /// </summary>
    /// <param name="historyRepository">The download history.</param>
    /// <param name="qualitySelector">Orders an item's video URLs by the subscription's quality settings.</param>
    /// <param name="ffmpegService">Probes resolution and length.</param>
    /// <param name="rejections">Upgrades turned down recently.</param>
    /// <param name="logger">The logger.</param>
    public QualityUpgradeService(
        IDownloadHistoryRepository historyRepository,
        IVideoQualitySelector qualitySelector,
        IFFmpegService ffmpegService,
        QualityUpgradeRejections rejections,
        ILogger<QualityUpgradeService> logger)
    {
        _historyRepository = historyRepository;
        _qualitySelector = qualitySelector;
        _ffmpegService = ffmpegService;
        _rejections = rejections;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<DownloadJob?> TryBuildUpgradeJobAsync(Subscription subscription, ResultItemDto item, CancellationToken cancellationToken)
    {
        var settings = subscription.Download;
        if (!settings.UpgradeQuality
            || settings.UseStreamingUrlFiles
            || settings.SelectionOrder != QualitySelectionOrder.HighestToLowest
            || subscription.IsVirtual)
        {
            return null;
        }

        var history = await _historyRepository.GetAllByItemIdAndSubscriptionIdAsync(item.Id, subscription.Id).ConfigureAwait(false);
        var videoEntries = history.Where(e => IsVideoFile(e.DownloadPath)).ToList();
        if (videoEntries.Count == 0)
        {
            return null;
        }

        var latest = videoEntries[^1];
        var path = latest.DownloadPath;
        var downloadedQuality = videoEntries
            .Where(e => string.Equals(e.DownloadPath, path, StringComparison.Ordinal))
            .Select(e => FindQuality(item.VideoUrls, e.VideoUrl))
            .Max();

        // Cheap test first: without a better quality index on offer, nothing needs probing.
        if (downloadedQuality is null || !item.VideoUrls.Any(v => v.Quality > downloadedQuality))
        {
            return null;
        }

        if (!File.Exists(path))
        {
            return null;
        }

        var better = (await _qualitySelector.GetOrderedCandidatesAsync(item.VideoUrls, settings, cancellationToken).ConfigureAwait(false))
            .Where(v => v.Quality > downloadedQuality)
            .ToList();
        if (better.Count == 0 || _rejections.IsRejected(item.Id))
        {
            return null;
        }

        var local = await _ffmpegService.GetMediaInfoAsync(path, cancellationToken).ConfigureAwait(false);
        if (local?.Height is not int localHeight || local.Duration is not TimeSpan localDuration)
        {
            _logger.LogDebug("Could not read resolution and length of '{Path}'; not checking it for a better quality.", path);
            _rejections.Reject(item.Id, QualityUpgradeRejections.UnreachableLifetime);
            return null;
        }

        var anyReachable = false;
        foreach (var candidate in better)
        {
            foreach (var url in WithZdfMirror(candidate.Url))
            {
                var remote = await _ffmpegService.GetMediaInfoAsync(url, cancellationToken).ConfigureAwait(false);
                if (remote?.Height is not int remoteHeight || remote.Duration is not TimeSpan remoteDuration)
                {
                    continue;
                }

                anyReachable = true;
                var difference = (remoteDuration - localDuration).Duration();
                if (remoteHeight <= localHeight)
                {
                    _logger.LogInformation(
                        "Not upgrading '{Title}': '{Url}' is {RemoteHeight}p, the file on disk already {LocalHeight}p.",
                        item.Title,
                        url,
                        remoteHeight,
                        localHeight);
                    continue;
                }

                if (difference > MaxDurationDifference)
                {
                    _logger.LogInformation(
                        "Not upgrading '{Title}' to {RemoteHeight}p: its length differs from the file on disk by {Difference:0.0} s ({Remote} vs. {Local}), so it is probably another cut.",
                        item.Title,
                        remoteHeight,
                        difference.TotalSeconds,
                        remoteDuration,
                        localDuration);
                    continue;
                }

                _logger.LogInformation(
                    "Upgrading '{Title}' from {LocalHeight}p to {RemoteHeight}p ('{Url}'), same length within {Difference:0.00} s.",
                    item.Title,
                    localHeight,
                    remoteHeight,
                    url,
                    difference.TotalSeconds);

                // Not again until this one ran: a run while the job still waits in the queue would
                // otherwise queue the same upgrade a second time. Success updates the history, so
                // the next look finds the better quality on disk anyway.
                _rejections.Reject(item.Id, QualityUpgradeRejections.UnreachableLifetime);
                return BuildJob(subscription, item, latest, url, localDuration);
            }
        }

        _rejections.Reject(
            item.Id,
            anyReachable ? QualityUpgradeRejections.MismatchLifetime : QualityUpgradeRejections.UnreachableLifetime);
        return null;
    }

    /// <summary>
    /// Finds the quality index of the item's video URL that <paramref name="downloadedUrl"/> is -
    /// directly or on ZDF's other server.
    /// </summary>
    /// <param name="videoUrls">The item's current video URLs.</param>
    /// <param name="downloadedUrl">The URL recorded in the download history.</param>
    /// <returns>The quality index, or null when the URL is none of them.</returns>
    internal static int? FindQuality(IReadOnlyList<VideoUrlDto> videoUrls, string downloadedUrl)
    {
        foreach (var video in videoUrls)
        {
            if (string.Equals(video.Url, downloadedUrl, StringComparison.OrdinalIgnoreCase)
                || (ZdfMirrorHost.TryGetMirrorUrl(video.Url, out var mirror) && string.Equals(mirror, downloadedUrl, StringComparison.OrdinalIgnoreCase)))
            {
                return video.Quality;
            }
        }

        return null;
    }

    private static IEnumerable<string> WithZdfMirror(string url)
    {
        yield return url;
        if (ZdfMirrorHost.TryGetMirrorUrl(url, out var mirror) && mirror is not null)
        {
            yield return mirror;
        }
    }

    private static bool IsVideoFile(string path) =>
        _videoExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    private static DownloadJob BuildJob(Subscription subscription, ResultItemDto item, DownloadHistoryEntry downloaded, string url, TimeSpan expectedDuration)
    {
        var language = string.IsNullOrWhiteSpace(downloaded.Language) ? "deu" : downloaded.Language;
        var title = string.IsNullOrWhiteSpace(downloaded.Title) ? item.Title : downloaded.Title;
        var videoInfo = new VideoInfo { Title = title, Language = language };

        var job = new DownloadJob
        {
            ItemId = item.Id,
            Title = title,
            ItemInfo = videoInfo,
            MediaMetadata = MediaMetadataFactory.Create(item, url, null, videoInfo),
        };

        job.DownloadItems.Add(new DownloadItem
        {
            SourceUrl = url,
            DestinationPath = downloaded.DownloadPath,
            ReplaceFilePath = downloaded.DownloadPath,
            ExpectedDuration = expectedDuration,
            Language = language,
            CleanAudioTrackLabel = subscription.Download.CleanAudioTrackLabels,
            JobType = DownloadType.FFmpegDownload
        });

        return job;
    }
}
