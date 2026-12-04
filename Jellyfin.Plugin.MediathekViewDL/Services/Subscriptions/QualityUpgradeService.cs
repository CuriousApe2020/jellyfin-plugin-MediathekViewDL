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
            || subscription.IsVirtual
            || _rejections.IsRejected(item.Id))
        {
            return null;
        }

        var history = await _historyRepository.GetAllByItemIdAndSubscriptionIdAsync(item.Id, subscription.Id).ConfigureAwait(false);
        var videoEntries = history.Where(e => IsVideoFile(e.DownloadPath)).ToList();
        if (videoEntries.Count > 0)
        {
            return await TryUpgradeVideoAsync(subscription, item, videoEntries, history, cancellationToken).ConfigureAwait(false);
        }

        // An item stored only as an audio track: an original version or audio description found as
        // a search result of its own and put next to another item's video (e.g. ZDF's "a3a4" English).
        var audioEntries = history.Where(e => IsAudioFile(e.DownloadPath)).ToList();
        return audioEntries.Count > 0
            ? await TryUpgradeAudioTrackAsync(subscription, item, audioEntries, cancellationToken).ConfigureAwait(false)
            : null;
    }

    private async Task<DownloadJob?> TryUpgradeVideoAsync(
        Subscription subscription,
        ResultItemDto item,
        List<DownloadHistoryEntry> videoEntries,
        IReadOnlyList<DownloadHistoryEntry> history,
        CancellationToken cancellationToken)
    {
        var downloaded = FindDownloaded(item, videoEntries);
        var better = await GetBetterCandidatesAsync(subscription, item, downloaded, cancellationToken).ConfigureAwait(false);
        if (downloaded is null || better is null)
        {
            return null;
        }

        var local = await _ffmpegService.GetMediaInfoAsync(downloaded.Entry.DownloadPath, cancellationToken).ConfigureAwait(false);
        if (local?.Height is not int localHeight || local.Duration is not TimeSpan localDuration)
        {
            _logger.LogDebug("Could not read resolution and length of '{Path}'; not checking it for a better quality.", downloaded.Entry.DownloadPath);
            _rejections.Reject(item.Id, QualityUpgradeRejections.UnreachableLifetime);
            return null;
        }

        var anyReachable = false;
        foreach (var url in better.SelectMany(c => WithZdfMirror(c.Url)))
        {
            var remote = await _ffmpegService.GetMediaInfoAsync(url, cancellationToken).ConfigureAwait(false);
            if (remote?.Height is not int remoteHeight || remote.Duration is not TimeSpan remoteDuration)
            {
                continue;
            }

            anyReachable = true;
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

            if (!IsSameLength(item, remoteHeight + "p", remoteDuration, localDuration))
            {
                continue;
            }

            _logger.LogInformation(
                "Upgrading '{Title}' from {LocalHeight}p to {RemoteHeight}p ('{Url}').",
                item.Title,
                localHeight,
                remoteHeight,
                url);

            var job = NewJob(item, downloaded.Entry, url);
            job.DownloadItems.Add(new DownloadItem
            {
                SourceUrl = url,
                DestinationPath = downloaded.Entry.DownloadPath,
                ReplaceFilePath = downloaded.Entry.DownloadPath,
                ExpectedDuration = localDuration,
                Language = job.ItemInfo.Language,
                CleanAudioTrackLabel = subscription.Download.CleanAudioTrackLabels,
                JobType = DownloadType.FFmpegDownload
            });

            await AddDerivedAudioTracksAsync(subscription, job, history, downloaded.Entry.VideoUrl, url, cancellationToken).ConfigureAwait(false);

            // Not again until this one ran: a run while the job still waits in the queue would
            // otherwise queue the same upgrade a second time. Success updates the history, so
            // the next look finds the better quality on disk anyway.
            _rejections.Reject(item.Id, QualityUpgradeRejections.UnreachableLifetime);
            return job;
        }

        _rejections.Reject(item.Id, anyReachable ? QualityUpgradeRejections.MismatchLifetime : QualityUpgradeRejections.UnreachableLifetime);
        return null;
    }

    /// <summary>
    /// Upgrades an item that was stored only as an audio track. Its quality index is the only measure
    /// of "better" (an audio file has no resolution); the length check is the same as for videos.
    /// </summary>
    private async Task<DownloadJob?> TryUpgradeAudioTrackAsync(
        Subscription subscription,
        ResultItemDto item,
        List<DownloadHistoryEntry> audioEntries,
        CancellationToken cancellationToken)
    {
        var downloaded = FindDownloaded(item, audioEntries);
        var better = await GetBetterCandidatesAsync(subscription, item, downloaded, cancellationToken).ConfigureAwait(false);
        if (downloaded is null || better is null)
        {
            return null;
        }

        var path = downloaded.Entry.DownloadPath;
        var local = await _ffmpegService.GetMediaInfoAsync(path, cancellationToken).ConfigureAwait(false);
        if (local?.Duration is not TimeSpan localDuration)
        {
            _rejections.Reject(item.Id, QualityUpgradeRejections.UnreachableLifetime);
            return null;
        }

        var anyReachable = false;
        foreach (var url in better.SelectMany(c => WithZdfMirror(c.Url)))
        {
            var remote = await _ffmpegService.GetMediaInfoAsync(url, cancellationToken).ConfigureAwait(false);
            if (remote?.Duration is not TimeSpan remoteDuration)
            {
                continue;
            }

            anyReachable = true;
            if (!IsSameLength(item, "audio track", remoteDuration, localDuration))
            {
                continue;
            }

            _logger.LogInformation("Upgrading the audio track '{Path}' of '{Title}' to the better quality '{Url}'.", path, item.Title, url);
            var job = NewJob(item, downloaded.Entry, url);
            job.DownloadItems.Add(AudioTrackItem(subscription, path, url, localDuration));
            _rejections.Reject(item.Id, QualityUpgradeRejections.UnreachableLifetime);
            return job;
        }

        _rejections.Reject(item.Id, anyReachable ? QualityUpgradeRejections.MismatchLifetime : QualityUpgradeRejections.UnreachableLifetime);
        return null;
    }

    /// <summary>
    /// Adds the audio tracks derived from the video's own URL (ARD's "_sendeton_" pattern, see
    /// <see cref="SecondaryAudioUrlHelper"/>) to an upgrade: their URL follows the video's quality,
    /// so the better video URL leads to the better track.
    /// </summary>
    private async Task AddDerivedAudioTracksAsync(
        Subscription subscription,
        DownloadJob job,
        IReadOnlyList<DownloadHistoryEntry> history,
        string oldVideoUrl,
        string newVideoUrl,
        CancellationToken cancellationToken)
    {
        var oldCandidates = SecondaryAudioUrlHelper.DetectCandidates(oldVideoUrl);
        var newCandidates = SecondaryAudioUrlHelper.DetectCandidates(newVideoUrl);
        if (oldCandidates.Count == 0 || newCandidates.Count == 0)
        {
            return;
        }

        var latestPerFile = history
            .Where(e => IsAudioFile(e.DownloadPath))
            .GroupBy(e => e.DownloadPath, StringComparer.Ordinal)
            .Select(g => g.Last());
        foreach (var entry in latestPerFile)
        {
            var kind = oldCandidates.FirstOrDefault(c => string.Equals(c.Url, entry.VideoUrl, StringComparison.OrdinalIgnoreCase))?.Kind;
            var newUrl = kind is null ? null : newCandidates.FirstOrDefault(c => c.Kind == kind)?.Url;
            if (newUrl is null || !File.Exists(entry.DownloadPath))
            {
                continue;
            }

            var local = await _ffmpegService.GetMediaInfoAsync(entry.DownloadPath, cancellationToken).ConfigureAwait(false);
            var remote = await _ffmpegService.GetMediaInfoAsync(newUrl, cancellationToken).ConfigureAwait(false);
            if (local?.Duration is TimeSpan localDuration
                && remote?.Duration is TimeSpan remoteDuration
                && (remoteDuration - localDuration).Duration() <= MaxDurationDifference)
            {
                job.DownloadItems.Add(AudioTrackItem(subscription, entry.DownloadPath, newUrl, localDuration));
            }
        }
    }

    /// <summary>
    /// Finds which of the item's video URLs is on disk: the best quality index among the URLs the
    /// history recorded for the most recently written file.
    /// </summary>
    private static Downloaded? FindDownloaded(ResultItemDto item, List<DownloadHistoryEntry> entries)
    {
        var path = entries[^1].DownloadPath;
        return entries
            .Where(e => string.Equals(e.DownloadPath, path, StringComparison.Ordinal))
            .Select(e => (Entry: e, Quality: FindQuality(item.VideoUrls, e.VideoUrl)))
            .Where(m => m.Quality is not null)
            .OrderBy(m => m.Quality)
            .Select(m => new Downloaded(m.Entry, m.Quality!.Value))
            .LastOrDefault();
    }

    /// <summary>
    /// Returns the item's URLs of a higher quality index than the downloaded one, best first, or
    /// null when there is nothing to check: no such URL (the cheap test that spares probing), or
    /// the file is gone.
    /// </summary>
    private async Task<List<VideoUrlDto>?> GetBetterCandidatesAsync(Subscription subscription, ResultItemDto item, Downloaded? downloaded, CancellationToken cancellationToken)
    {
        if (downloaded is null
            || !item.VideoUrls.Any(v => v.Quality > downloaded.Quality)
            || !File.Exists(downloaded.Entry.DownloadPath))
        {
            return null;
        }

        var better = (await _qualitySelector.GetOrderedCandidatesAsync(item.VideoUrls, subscription.Download, cancellationToken).ConfigureAwait(false))
            .Where(v => v.Quality > downloaded.Quality)
            .ToList();
        return better.Count > 0 ? better : null;
    }

    private bool IsSameLength(ResultItemDto item, string what, TimeSpan remoteDuration, TimeSpan localDuration)
    {
        var difference = (remoteDuration - localDuration).Duration();
        if (difference <= MaxDurationDifference)
        {
            return true;
        }

        _logger.LogInformation(
            "Not upgrading '{Title}' to the better {What}: its length differs from the file on disk by {Difference:0.0} s ({Remote} vs. {Local}), so it is probably another cut.",
            item.Title,
            what,
            difference.TotalSeconds,
            remoteDuration,
            localDuration);
        return false;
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

    private static bool IsAudioFile(string path) =>
        string.Equals(Path.GetExtension(path), ".mka", StringComparison.OrdinalIgnoreCase);

    private static DownloadJob NewJob(ResultItemDto item, DownloadHistoryEntry downloaded, string url)
    {
        var language = string.IsNullOrWhiteSpace(downloaded.Language) ? "deu" : downloaded.Language;
        var title = string.IsNullOrWhiteSpace(downloaded.Title) ? item.Title : downloaded.Title;
        var videoInfo = new VideoInfo { Title = title, Language = language };
        return new DownloadJob
        {
            ItemId = item.Id,
            Title = title,
            ItemInfo = videoInfo,
            MediaMetadata = MediaMetadataFactory.Create(item, url, null, videoInfo),
        };
    }

    /// <summary>
    /// Builds the replacement of an audio track file. Its language and kind come from its own name
    /// ("Title.eng.mka", "Title [AD].deu.mka"), which is how it was written in the first place.
    /// </summary>
    private static DownloadItem AudioTrackItem(Subscription subscription, string path, string url, TimeSpan expectedDuration)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var language = LanguageCodes.Normalize(Path.GetExtension(name).TrimStart('.')) ?? "und";
        return new DownloadItem
        {
            SourceUrl = url,
            DestinationPath = path,
            ReplaceFilePath = path,
            ExpectedDuration = expectedDuration,
            Language = language,
            IsAudioDescription = name.Contains("[AD]", StringComparison.Ordinal),
            CleanAudioTrackLabel = subscription.Download.CleanAudioTrackLabels,
            JobType = DownloadType.AudioExtraction
        };
    }

    private sealed record Downloaded(DownloadHistoryEntry Entry, int Quality);
}
