using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Handlers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Helpers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Sync;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using MediathekView.Api.Models;
using MediathekView.Api.Models.ResourceItem;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;

/// <summary>
/// Replaces downloaded episodes with a better quality of the same broadcast.
/// </summary>
/// <remarks>
/// Example: on 3 December ZDF's HD file of "Der Mann mit dem goldenen Colt" was gone from one of its
/// servers, so the 808k version (480x270) was downloaded - the video and, as a search result of its
/// own, the English track next to it. Once an item is in the download history it is never looked at
/// again; this service is the second look.
/// <para>
/// What is on disk comes from the history: the URLs recorded for a file, matched against the item's
/// current video URLs (also across ZDF's two servers). Only when one of those offers a higher
/// quality index is anything probed, which keeps the check cheap for the many items that were
/// downloaded in the best quality to begin with. A better video must be reachable and of a higher
/// resolution. Its length then decides how much is replaced:
/// </para>
/// <list type="bullet">
/// <item><b>Same length</b> (within one frame, <see cref="UpgradeTolerance"/>): only the video, and
/// the audio track files next to it where a better one of the same length exists. Subtitle files
/// stay, and what is embedded in the old video (subtitles, tracks added by hand) is carried over -
/// all of it still in sync.</item>
/// <item><b>Different length</b>: everything is fetched anew, with the subscription's current
/// settings - video, every audio track file, subtitles - and swapped in together. If anything next
/// to the video cannot be fetched again (a subtitle file the plugin did not write, a track the
/// broadcaster no longer offers, subtitles or tracks embedded by hand), nothing is replaced: it
/// would end up out of sync.</item>
/// </list>
/// Only subscriptions that prefer the highest quality are upgraded; one that asks for the lowest
/// first chose the small files on purpose.
/// </remarks>
public class QualityUpgradeService : IQualityUpgradeService
{
    /// <summary>
    /// The quality index of a file whose recorded URL is none of the item's current ones.
    /// </summary>
    private const int UnknownQuality = int.MinValue;

    /// <summary>
    /// How much higher the audio bit rate must be to count as better when the quality on disk is
    /// unknown - the file on disk is a Matroska copy, measured a few percent high.
    /// </summary>
    private const double MinAudioBitRateGain = 1.1;

    /// <summary>
    /// How much shorter a better version may be before it counts as possibly incomplete and is not
    /// used to replace a whole episode.
    /// </summary>
    public static readonly TimeSpan MaxShortening = TimeSpan.FromMinutes(1);

    private static readonly string[] _videoExtensions = [".mkv", ".mp4", ".webm", ".ts"];
    private static readonly string[] _subtitleExtensions = [".vtt", ".ttml", ".srt", ".ass", ".ssa", ".sub", ".idx", ".sup"];

    private readonly IDownloadHistoryRepository _historyRepository;
    private readonly IVideoQualitySelector _qualitySelector;
    private readonly IFFmpegService _ffmpegService;
    private readonly SubtitleJobBuilder _subtitleJobBuilder;
    private readonly QualityUpgradeRejections _rejections;
    private readonly ILogger<QualityUpgradeService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="QualityUpgradeService"/> class.
    /// </summary>
    /// <param name="historyRepository">The download history.</param>
    /// <param name="qualitySelector">Orders an item's video URLs by the subscription's quality settings.</param>
    /// <param name="ffmpegService">Probes resolution, length and tracks.</param>
    /// <param name="subtitleJobBuilder">Fetches subtitles again for a whole-episode replacement.</param>
    /// <param name="rejections">Upgrades turned down recently.</param>
    /// <param name="logger">The logger.</param>
    public QualityUpgradeService(
        IDownloadHistoryRepository historyRepository,
        IVideoQualitySelector qualitySelector,
        IFFmpegService ffmpegService,
        SubtitleJobBuilder subtitleJobBuilder,
        QualityUpgradeRejections rejections,
        ILogger<QualityUpgradeService> logger)
    {
        _historyRepository = historyRepository;
        _qualitySelector = qualitySelector;
        _ffmpegService = ffmpegService;
        _subtitleJobBuilder = subtitleJobBuilder;
        _rejections = rejections;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DownloadJob>> BuildUpgradeJobsAsync(Subscription subscription, IReadOnlyList<KnownDownload> downloadedItems, CancellationToken cancellationToken)
    {
        var jobs = new List<DownloadJob>();
        var settings = subscription.Download;
        if (!settings.UpgradeQuality
            || settings.UseStreamingUrlFiles
            || settings.SelectionOrder != QualitySelectionOrder.HighestToLowest
            || subscription.IsVirtual)
        {
            return jobs;
        }

        // Videos first: an upgrade takes the audio track files next to the video along, so those
        // must not be upgraded a second time on their own afterwards.
        var claimed = new HashSet<string>(StringComparer.Ordinal);

        // MediathekView often lists the same film twice (e.g. on ZDF and ZDFneo, with the same
        // URLs). The second listing was skipped at download time because the file existed, but the
        // history recorded it with the same path - so each file is looked at once per run, or the
        // same upgrade was probed and queued once per listing.
        var checkedFiles = new HashSet<string>(StringComparer.Ordinal);
        var audioOnly = new List<(ResultItemDto Item, List<DownloadHistoryEntry> Entries)>();
        var run = new RunItems(downloadedItems);
        foreach (var (item, knownPath) in downloadedItems)
        {
            if (_rejections.IsRejected(item.Id))
            {
                continue;
            }

            // Recognized by its path (re-published under a new id): its history is the entry of that file.
            IReadOnlyList<DownloadHistoryEntry> history;
            if (knownPath is null)
            {
                history = await _historyRepository.GetAllByItemIdAndSubscriptionIdAsync(item.Id, subscription.Id).ConfigureAwait(false);
            }
            else
            {
                var entry = await _historyRepository.GetLatestByDownloadPathAsync(knownPath, subscription.Id).ConfigureAwait(false);
                history = entry is null ? Array.Empty<DownloadHistoryEntry>() : new[] { entry };
            }

            var videoEntries = history.Where(e => HasExtension(e.DownloadPath, _videoExtensions)).ToList();
            if (videoEntries.Count == 0)
            {
                var audioEntries = history.Where(e => IsAudioFile(e.DownloadPath)).ToList();
                if (audioEntries.Count > 0)
                {
                    audioOnly.Add((item, audioEntries));
                }

                continue;
            }

            if (!checkedFiles.Add(videoEntries[^1].DownloadPath))
            {
                continue;
            }

            var job = await TryUpgradeVideoAsync(subscription, item, videoEntries, run, cancellationToken).ConfigureAwait(false);
            if (job is not null)
            {
                jobs.Add(job);
                claimed.UnionWith(job.DownloadItems.Select(i => i.DestinationPath));
                claimed.UnionWith(Companions(videoEntries[^1].DownloadPath));
            }
        }

        foreach (var (item, entries) in audioOnly)
        {
            if (claimed.Contains(entries[^1].DownloadPath) || !checkedFiles.Add(entries[^1].DownloadPath))
            {
                continue;
            }

            var job = await TryUpgradeAudioTrackAsync(subscription, item, entries, cancellationToken).ConfigureAwait(false);
            if (job is not null)
            {
                jobs.Add(job);
                claimed.UnionWith(job.DownloadItems.Select(i => i.DestinationPath));
            }
        }

        jobs.AddRange(await PlanResyncJobsAsync(subscription, run, claimed).ConfigureAwait(false));
        return jobs;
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
            if (SameUrl(video.Url, downloadedUrl))
            {
                return video.Quality;
            }
        }

        return null;
    }

    /// <summary>
    /// Lists the files next to a video that belong to it: audio tracks and subtitles named after it
    /// ("Title.eng.mka", "Title [AD].deu.mka", "Title.deu.sdh.vtt").
    /// </summary>
    /// <param name="videoPath">The video file.</param>
    /// <returns>The companion files.</returns>
    internal static IReadOnlyList<string> Companions(string videoPath)
    {
        var directory = Path.GetDirectoryName(videoPath);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
        {
            return Array.Empty<string>();
        }

        var baseName = Path.GetFileNameWithoutExtension(videoPath);
        return Directory.EnumerateFiles(directory)
            .Where(f => !string.Equals(f, videoPath, StringComparison.Ordinal))
            .Where(f =>
            {
                var name = Path.GetFileName(f);
                return (name.StartsWith(baseName + ".", StringComparison.Ordinal) || name.StartsWith(baseName + " [", StringComparison.Ordinal))
                    && (IsAudioFile(f) || HasExtension(f, _subtitleExtensions));
            })
            .OrderBy(f => f, StringComparer.Ordinal)
            .ToList();
    }

    private async Task<DownloadJob?> TryUpgradeVideoAsync(
        Subscription subscription,
        ResultItemDto item,
        List<DownloadHistoryEntry> videoEntries,
        RunItems runItems,
        CancellationToken cancellationToken)
    {
        var downloaded = FindDownloaded(item, videoEntries);
        var better = await GetBetterCandidatesAsync(subscription, item, downloaded, cancellationToken).ConfigureAwait(false);
        if (downloaded is null || better is null)
        {
            return null;
        }

        var videoPath = downloaded.Entry.DownloadPath;
        var local = await _ffmpegService.GetMediaInfoAsync(videoPath, cancellationToken).ConfigureAwait(false);
        if (local?.Height is not int localHeight || local.Duration is not TimeSpan localDuration)
        {
            _logger.LogDebug("Could not read resolution and length of '{Path}'; not checking it for a better quality.", videoPath);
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
                // The candidates come best first: when the best one reached is not sharper, the ones
                // after it (its mirror, the lower qualities) are not either - no need to ask for them.
                // Debug: after a restart every episode is checked again, and a line per episode at
                // information level buried everything else in the log (several hundred per run).
                _logger.LogDebug("Not upgrading '{Title}': '{Url}' is {RemoteHeight}p, the file on disk already {LocalHeight}p.", item.Title, url, remoteHeight, localHeight);
                break;
            }

            var frameRate = local.FrameRate ?? remote.FrameRate;
            DownloadJob? job;
            if (UpgradeTolerance.IsSameLength(remoteDuration, localDuration, frameRate))
            {
                job = await BuildSameLengthJobAsync(subscription, item, downloaded, url, localDuration, frameRate, runItems, cancellationToken).ConfigureAwait(false);
                _logger.LogInformation("Upgrading '{Title}' from {LocalHeight}p to {RemoteHeight}p ('{Url}'); same length, subtitles stay.", item.Title, localHeight, remoteHeight, url);
            }
            else if (remoteDuration < localDuration - MaxShortening)
            {
                _logger.LogInformation(
                    "Not upgrading '{Title}' to {RemoteHeight}p: it is {Remote}, the file on disk {Local} - possibly incomplete.",
                    item.Title,
                    remoteHeight,
                    remoteDuration,
                    localDuration);
                continue;
            }
            else
            {
                job = await BuildNewVersionJobAsync(subscription, item, downloaded, url, localHeight, remoteHeight, runItems, cancellationToken).ConfigureAwait(false);
                if (job?.VersionUpgrade is not VersionUpgrade plan)
                {
                    continue;
                }

                _logger.LogInformation(
                    "Upgrading '{Title}' from {LocalHeight}p to {RemoteHeight}p ('{Url}'); its length differs ({Remote} vs. {Local}), so it is downloaded as a new version with every language synchronised to it - {Outcome}.",
                    item.Title,
                    localHeight,
                    remoteHeight,
                    url,
                    remoteDuration,
                    localDuration,
                    plan.ReplaceOld ? "it then replaces the old one" : $"the old one stays next to it ({plan.KeptBecause})");
            }

            // Not again until this one ran: a run while the job still waits in the queue would
            // otherwise queue the same upgrade a second time. Success updates the history, so the
            // next look finds the better quality on disk anyway.
            _rejections.Reject(item.Id, QualityUpgradeRejections.UnreachableLifetime);
            return job;
        }

        _rejections.Reject(item.Id, anyReachable ? QualityUpgradeRejections.MismatchLifetime : QualityUpgradeRejections.UnreachableLifetime);
        return null;
    }

    /// <summary>
    /// Builds the upgrade for a video of the same length: the video (merged with what is embedded in
    /// the old one) and every audio track file next to it that exists in a better quality of the same
    /// length. Subtitle files are left alone - they still fit.
    /// </summary>
    private async Task<DownloadJob> BuildSameLengthJobAsync(
        Subscription subscription,
        ResultItemDto item,
        Downloaded downloaded,
        string url,
        TimeSpan length,
        double? frameRate,
        RunItems runItems,
        CancellationToken cancellationToken)
    {
        var job = NewJob(item, downloaded.Entry, url);
        var videoPath = downloaded.Entry.DownloadPath;
        job.DownloadItems.Add(new DownloadItem
        {
            SourceUrl = url,
            DestinationPath = videoPath,
            ReplaceFilePath = videoPath,
            ExpectedDuration = length,
            DurationTolerance = UpgradeTolerance.For(frameRate),
            Language = job.ItemInfo.Language,
            CleanAudioTrackLabel = subscription.Download.CleanAudioTrackLabels,
            JobType = DownloadType.FFmpegDownload
        });

        foreach (var trackPath in Companions(videoPath).Where(IsAudioFile))
        {
            var source = await FindAudioTrackSourceAsync(subscription, item, downloaded.Entry.VideoUrl, url, trackPath, length, frameRate, runItems, onlyBetter: true, cancellationToken).ConfigureAwait(false);
            if (source.Url is not null)
            {
                var track = AudioTrackItem(subscription, trackPath, source.Url, length, frameRate);
                track.ReplaceFilePath = trackPath;
                track.SourceItemId = source.ItemId;
                job.DownloadItems.Add(track);
            }
        }

        return job;
    }

    /// <summary>
    /// Tells whether a foreign-language track file belongs to a video in that same language
    /// ("Film.eng.mka" next to "Film.eng.mkv" only). German tracks next to a German video are not
    /// meant: those are audio description or plain language.
    /// </summary>
    /// <param name="trackPath">The track file.</param>
    /// <param name="videoPath">The video it was matched to.</param>
    /// <returns>True when the track only repeats the video's own language.</returns>
    internal static bool IsVideosOwnLanguage(string trackPath, string videoPath)
    {
        var language = AudioExtractionHandler.LanguageOf(trackPath);
        return language is not null
            && language != "deu"
            && !OriginalVersionLanguagePolicy.IsUndefined(language)
            && !Path.GetFileName(trackPath).Contains(" [AD]", StringComparison.Ordinal)
            && string.Equals(language, AudioExtractionHandler.VideoLanguageOf(videoPath), StringComparison.Ordinal);
    }

    /// <summary>
    /// Plans the synchronisation of audio track files the plugin stored next to a video (".eng.mka")
    /// without checking how they line up with it - every such file of the subscription, also of
    /// programmes no longer offered: those are synchronised by sound alone. Measuring happens in the
    /// queued job, not here: it decodes a few minutes of both, which would hold up the subscription run.
    /// </summary>
    private async Task<List<DownloadJob>> PlanResyncJobsAsync(Subscription subscription, RunItems runItems, HashSet<string> claimed)
    {
        var jobs = new List<DownloadJob>();
        var planned = new HashSet<string>(StringComparer.Ordinal);
        var history = await _historyRepository.GetBySubscriptionIdAsync(subscription.Id).ConfigureAwait(false);
        foreach (var entry in history ?? [])
        {
            if (PlanMergeOfVersions(subscription, entry, claimed, planned) is { } merge)
            {
                jobs.Add(merge);
                continue;
            }

            var path = entry.DownloadPath;
            if (!IsAudioFile(path)
                || claimed.Contains(path)
                || !planned.Add(path)
                || _rejections.IsRejected(AudioResyncHandler.RejectionKey(path))
                || !File.Exists(path)
                || AudioExtractionHandler.FindVideoNextTo(path) is not { } video)
            {
                continue;
            }

            // A foreign-language track next to a video in that same language only (no German video
            // beside it) is the video's own sound a second time: built in, the video would hold the
            // language twice. Checked again only in a week, so the log does not repeat it every run.
            if (IsVideosOwnLanguage(path, video))
            {
                _rejections.Reject(AudioResyncHandler.RejectionKey(path), QualityUpgradeRejections.MismatchLifetime);
                _logger.LogInformation(
                    "Not checking '{Track}': '{Video}' is in that language itself, so the track would only add the same language a second time. It can probably be deleted.",
                    path,
                    video);
                continue;
            }

            // Should the sound not line up clearly, the picture is compared - in the smallest version,
            // read in short stretches; the best version is at hand should it turn out to be cut
            // differently. Without a source still offered, only the sound is used.
            var source = runItems.Find(entry.ItemId, path);
            var best = source is null ? null : Best(source);
            var smallest = source?.VideoUrls.OrderBy(v => v.Quality).Select(v => v.Url).FirstOrDefault();
            // Not offered any more: sound alone - the recorded address is usually gone with it.
            var measureUrl = smallest ?? string.Empty;
            var fallbacks = best is { } b ? b.Fallbacks.Prepend(b.Url).ToList() : new List<string>();

            var track = AudioTrackItem(subscription, path, measureUrl, TimeSpan.Zero, null);
            var title = string.IsNullOrWhiteSpace(entry.Title) ? Path.GetFileNameWithoutExtension(path) : entry.Title;
            // Marked in the download list: most of these download nothing - they compare files on disk.
            var job = new DownloadJob { ItemId = entry.ItemId, Title = $"Tonspur-Abgleich: {title}", ItemInfo = new VideoInfo { Title = title, Language = "deu" } };
            job.DownloadItems.Add(new DownloadItem
            {
                SourceUrl = measureUrl,
                FallbackSourceUrls = fallbacks,
                DestinationPath = path,
                ReplaceFilePath = path,
                Language = track.Language,
                IsAudioDescription = track.IsAudioDescription,
                CleanAudioTrackLabel = track.CleanAudioTrackLabel,
                SourceItemId = entry.ItemId,
                JobType = DownloadType.AudioResync
            });
            jobs.Add(job);

            // Not again until this one ran.
            _rejections.Reject(AudioResyncHandler.RejectionKey(path), QualityUpgradeRejections.UnreachableLifetime);
            _logger.LogInformation("Checking whether '{Track}' is in sync with its video; queued.", path);
        }

        return jobs;
    }

    /// <summary>
    /// A German video and one in another language of the same film side by side ("Film.mkv" and
    /// "Film.eng.mkv", Jellyfin shows two versions): the other language is built into the German video,
    /// synchronised to its picture, taken from the file on disk - and that file goes afterwards. Cut
    /// differently, it stays as a version of its own ("Film - Englisch.mkv").
    /// </summary>
    /// <returns>The job, or null when the entry is not part of such a pair.</returns>
    private DownloadJob? PlanMergeOfVersions(Subscription subscription, DownloadHistoryEntry entry, HashSet<string> claimed, HashSet<string> planned)
    {
        var path = entry.DownloadPath;
        if (!HasExtension(path, [".mkv"]) || !File.Exists(path))
        {
            return null;
        }

        var directory = Path.GetDirectoryName(path)!;
        var language = AudioExtractionHandler.VideoLanguageOf(path);
        string german;
        string foreign;
        if (language == "deu")
        {
            german = path;
            var baseName = Path.GetFileNameWithoutExtension(path);
            foreign = Directory.EnumerateFiles(directory, baseName + ".*.mkv")
                .Where(f => Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(f)) == baseName)
                .Where(f => AudioExtractionHandler.VideoLanguageOf(f) is var l && l != "deu" && !OriginalVersionLanguagePolicy.IsUndefined(l))
                .Order(StringComparer.Ordinal)
                .FirstOrDefault() ?? string.Empty;
        }
        else if (!OriginalVersionLanguagePolicy.IsUndefined(language))
        {
            foreign = path;
            german = Path.Combine(directory, Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(path)) + ".mkv");
        }
        else
        {
            return null;
        }

        if (foreign.Length == 0 || !File.Exists(german) || !File.Exists(foreign))
        {
            return null;
        }

        var foreignLanguage = AudioExtractionHandler.VideoLanguageOf(foreign);
        var trackPath = Path.ChangeExtension(german, null) + "." + foreignLanguage + ".mka";
        var key = "merge:" + german;
        if (File.Exists(trackPath)
            || claimed.Contains(german)
            || claimed.Contains(foreign)
            || !planned.Add(key)
            || _rejections.IsRejected(key))
        {
            // A track file in that language is checked by the track check first; the merge follows.
            return null;
        }

        var title = Path.GetFileNameWithoutExtension(german);
        var job = new DownloadJob
        {
            ItemId = entry.ItemId,
            Title = $"Tonspur-Abgleich: {title}",
            ItemInfo = new VideoInfo { Title = title, Language = "deu" },
            ReplacesForeignVideo = foreign,
            ReplacementTarget = german
        };
        job.DownloadItems.Add(new DownloadItem
        {
            SourceUrl = foreign,
            DestinationPath = trackPath,
            Language = foreignLanguage,
            CleanAudioTrackLabel = subscription.Download.CleanAudioTrackLabels,
            SourceItemId = entry.ItemId,
            JobType = DownloadType.AudioExtraction
        });

        // Not again until this one ran.
        _rejections.Reject(key, QualityUpgradeRejections.UnreachableLifetime);
        _logger.LogInformation("'{German}' and '{Foreign}' are two versions of the same film; building the '{Language}' audio into the German one.", german, foreign, foreignLanguage);
        return job;
    }

    /// <summary>
    /// Builds the upgrade for a video of another length as a new version next to the old one
    /// ("Film - 1080p.mkv"): the better video, every language the old one has - built-in tracks,
    /// track files and language versions, each synchronised to the new video when it is downloaded -
    /// and subtitles as a fresh download would get them. When all of that can be fetched and nothing
    /// foreign belongs to the old version, the new one replaces it; otherwise both are kept.
    /// </summary>
    /// <returns>The job, or null when the old video cannot be read or the version exists already.</returns>
    private async Task<DownloadJob?> BuildNewVersionJobAsync(
        Subscription subscription,
        ResultItemDto item,
        Downloaded downloaded,
        string url,
        int localHeight,
        int remoteHeight,
        RunItems runItems,
        CancellationToken cancellationToken)
    {
        var videoPath = downloaded.Entry.DownloadPath;
        var newVideoPath = VersionUpgradeFiles.VersionPath(videoPath, $"{remoteHeight.ToString(CultureInfo.InvariantCulture)}p");
        if (string.Equals(newVideoPath, videoPath, StringComparison.Ordinal) || File.Exists(newVideoPath))
        {
            LogNotReplaced(item, $"'{Path.GetFileName(newVideoPath)}' exists already");
            return null;
        }

        var tracks = await VideoTracks.ListAsync(_ffmpegService, videoPath, cancellationToken).ConfigureAwait(false);
        if (tracks is null)
        {
            LogNotReplaced(item, "the tracks of the video on disk could not be listed");
            return null;
        }

        var job = NewJob(item, downloaded.Entry, url);
        var newBase = Path.ChangeExtension(newVideoPath, null);
        var oldBase = Path.ChangeExtension(videoPath, null);
        job.DownloadItems.Add(new DownloadItem
        {
            SourceUrl = url,
            DestinationPath = newVideoPath,
            Language = job.ItemInfo.Language,
            CleanAudioTrackLabel = subscription.Download.CleanAudioTrackLabels,
            JobType = DownloadType.FFmpegDownload
        });

        var keptBecause = new List<string>();
        var lostSubtitles = new List<string>();
        var oldFiles = new List<string> { videoPath };
        void Carry(string language, bool audioDescription, (string Url, IReadOnlyList<string> Fallbacks, string? ItemId)? source, string what)
        {
            if (source is not { } found)
            {
                keptBecause.Add($"{what} is no longer offered");
                return;
            }

            var suffix = audioDescription ? " [AD]" : string.Empty;
            job.DownloadItems.Add(new DownloadItem
            {
                SourceUrl = found.Url,
                FallbackSourceUrls = found.Fallbacks,
                DestinationPath = $"{newBase}.{language}{suffix}.mka",
                Language = language,
                IsAudioDescription = audioDescription,
                CleanAudioTrackLabel = subscription.Download.CleanAudioTrackLabels,
                SourceItemId = found.ItemId,
                JobType = DownloadType.AudioExtraction
            });
        }

        // 1. What is built into the old video: the plugin's own tracks are built into the new one again;
        //    anything else was added by someone else and stays with the old version.
        var mainLanguage = LanguageCodes.Normalize(downloaded.Entry.Language) ?? "deu";
        foreach (var track in tracks)
        {
            if (track.Type == "audio" && track.IsPluginTrack)
            {
                var language = track.Language ?? "und";
                Carry(language, track.IsAudioDescription, runItems.FindByUrl(track.Source!), $"the {language} audio built into the video");
            }
            else if (track.Type is "subtitle" or "attachment")
            {
                lostSubtitles.Add($"the video holds {track.Type}{(track.Language is null ? string.Empty : $" ({track.Language})")} that cannot be fetched again");
            }
            else if (track.Type == "audio" && track.Language is not null && track.Language != mainLanguage)
            {
                keptBecause.Add($"the video holds audio ({track.Language}) that cannot be fetched again");
            }
        }

        // 2. Track and subtitle files next to it.
        var unrecordedSubtitles = new List<string>();
        foreach (var companion in Companions(videoPath))
        {
            var entry = await _historyRepository.GetLatestByDownloadPathAsync(companion, subscription.Id).ConfigureAwait(false);
            var name = Path.GetFileName(companion);
            if (entry is null && !IsAudioFile(companion))
            {
                // Decided below, once it is known which subtitles the new version brings.
                unrecordedSubtitles.Add(companion);
                continue;
            }

            if (entry is null)
            {
                keptBecause.Add($"'{name}' was not downloaded by the plugin and cannot be fetched again");
                continue;
            }

            oldFiles.Add(companion);
            if (IsAudioFile(companion))
            {
                var track = AudioTrackItem(subscription, companion, string.Empty, TimeSpan.Zero, null);
                Carry(track.Language!, track.IsAudioDescription, FindTrackSource(item, downloaded.Entry.VideoUrl, url, entry, companion, runItems), $"the audio track '{name}'");
            }

            // Plugin subtitles are fetched again below - or dropped if the subscription no longer wants them.
        }

        // 3. Language versions kept as videos of their own ("Film - Englisch.mkv").
        foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(videoPath)!, Path.GetFileName(oldBase) + " - *.mkv"))
        {
            if (!EmbeddedAudioTrack.TryParseLanguageVersion(videoPath, file, out var language, out var audioDescription))
            {
                continue;
            }

            var entry = await _historyRepository.GetLatestByDownloadPathAsync(file, subscription.Id).ConfigureAwait(false);
            if (entry is null)
            {
                keptBecause.Add($"'{Path.GetFileName(file)}' was not downloaded by the plugin");
                continue;
            }

            oldFiles.Add(file);
            var source = runItems.Find(entry.ItemId, file);
            Carry(language, audioDescription, source is null ? null : Best(source), $"the language version '{Path.GetFileName(file)}'");
        }

        // 4. Subtitles as a fresh download of this subscription would get them, next to the new video.
        var paths = new DownloadPaths
        {
            DirectoryPath = Path.GetDirectoryName(newVideoPath)!,
            MainFilePath = newVideoPath,
            SubtitleFilePath = newBase + "." + job.ItemInfo.Language + ".ttml",
            MainType = FileType.Video
        };
        await _subtitleJobBuilder.AddSubtitlesAsync(subscription, job, item, url, paths, job.ItemInfo.Language, cancellationToken).ConfigureAwait(false);

        // A subtitle file the history does not know (written by an older version, or by hand) is only
        // lost if the new version brings nothing for it: "Film.deu.ttml" is covered by a fresh
        // "Film - 1080p.deu.ttml" or ".deu.vtt", and - in the same language - by ".deu.sdh.vtt" too.
        // Forced subtitles (only the foreign passages) are covered by forced ones only.
        var newSubtitleKinds = job.DownloadItems
            .Where(i => i.JobType == DownloadType.SubtitleDownload)
            .Select(i => SubtitleKind(Path.GetFileName(i.DestinationPath), Path.GetFileName(newBase)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var newSubtitleLanguages = newSubtitleKinds
            .Where(k => !IsForcedSubtitle(k))
            .Select(SubtitleLanguage)
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var subtitle in unrecordedSubtitles)
        {
            var kind = SubtitleKind(Path.GetFileName(subtitle), Path.GetFileName(oldBase));
            if (newSubtitleKinds.Contains(kind)
                || (!IsForcedSubtitle(kind) && SubtitleLanguage(kind) is { } language && newSubtitleLanguages.Contains(language)))
            {
                oldFiles.Add(subtitle);
                continue;
            }

            lostSubtitles.Add($"'{Path.GetFileName(subtitle)}' was not downloaded by the plugin, and the new version brings no subtitle in its language");
            if (subscription.Download.ReplaceDespiteLostSubtitles)
            {
                // Left behind under the old name it would end up next to the new video, out of sync.
                oldFiles.Add(subtitle);
            }
        }

        if (lostSubtitles.Count > 0 && subscription.Download.ReplaceDespiteLostSubtitles)
        {
            _logger.LogInformation(
                "The better version of '{Title}' replaces the old one although subtitles go with it (the subscription allows it): {Lost}.",
                item.Title,
                string.Join("; ", lostSubtitles));
        }
        else
        {
            keptBecause.AddRange(lostSubtitles);
        }

        job.VersionUpgrade = new VersionUpgrade(
            videoPath,
            newVideoPath,
            ReplaceOld: keptBecause.Count == 0,
            OldLabel: $"{localHeight.ToString(CultureInfo.InvariantCulture)}p",
            oldFiles,
            keptBecause.Count == 0 ? null : string.Join("; ", keptBecause));
        return job;
    }

    /// <summary>
    /// The kind of a subtitle file: its name after the video's, without the extension - ".deu" or
    /// ".deu.sdh" - so the same subtitle in another format counts as the same.
    /// </summary>
    /// <param name="fileName">The subtitle's file name.</param>
    /// <param name="videoBaseName">The video's file name without extension.</param>
    /// <returns>The kind.</returns>
    internal static string SubtitleKind(string fileName, string videoBaseName)
    {
        var rest = fileName.StartsWith(videoBaseName, StringComparison.Ordinal) ? fileName[videoBaseName.Length..] : fileName;
        return Path.ChangeExtension(rest, null) ?? rest;
    }

    /// <summary>
    /// The language a subtitle kind (".deu.sdh") names, or null when it names none (".srt" next to
    /// "Film.mkv" has the kind "").
    /// </summary>
    /// <param name="kind">The kind from <see cref="SubtitleKind"/>.</param>
    /// <returns>The normalized language, or null.</returns>
    internal static string? SubtitleLanguage(string kind)
    {
        var first = kind.TrimStart('.').Split('.', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return LanguageCodes.Normalize(first) is { } language && !OriginalVersionLanguagePolicy.IsUndefined(language) ? language : null;
    }

    private static bool IsForcedSubtitle(string kind) =>
        kind.Split('.').Contains("forced", StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Where an audio track file next to the video can be fetched for the new version, in any length -
    /// it is synchronised to the new video when downloaded. Tracks derived from the video's URL (ARD's
    /// "_sendeton_" pattern) follow the new video URL; tracks of a search result of their own are taken
    /// from that result in this run.
    /// </summary>
    private static (string Url, IReadOnlyList<string> Fallbacks, string? ItemId)? FindTrackSource(
        ResultItemDto videoItem,
        string oldVideoUrl,
        string newVideoUrl,
        DownloadHistoryEntry entry,
        string trackPath,
        RunItems runItems)
    {
        if (entry.ItemId == videoItem.Id)
        {
            var kind = SecondaryAudioUrlHelper.DetectCandidates(oldVideoUrl)
                .FirstOrDefault(c => SameUrl(c.Url, entry.VideoUrl))?.Kind;
            var derived = kind is null ? null : SecondaryAudioUrlHelper.DetectCandidates(newVideoUrl).FirstOrDefault(c => c.Kind == kind)?.Url;
            return derived is null ? null : (derived, WithZdfMirror(derived).Skip(1).ToList(), null);
        }

        var source = runItems.Find(entry.ItemId, trackPath);
        return source is null ? null : Best(source);
    }

    /// <summary>
    /// The best version of a search result, with the others (and the other ZDF server) as fallbacks.
    /// </summary>
    private static (string Url, IReadOnlyList<string> Fallbacks, string? ItemId)? Best(ResultItemDto source)
    {
        var urls = source.VideoUrls.OrderByDescending(v => v.Quality).SelectMany(v => WithZdfMirror(v.Url)).ToList();
        return urls.Count == 0 ? null : (urls[0], urls.Skip(1).ToList(), source.Id);
    }

    /// <summary>
    /// Upgrades an item that was stored only as an audio track and whose video did not take it along.
    /// Its quality index is the only measure of "better" (an audio file has no resolution).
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
            if (!UpgradeTolerance.IsSameLength(remoteDuration, localDuration, remote.FrameRate))
            {
                _logger.LogInformation(
                    "Not upgrading the audio track '{Path}': the better version is {Remote} long, the file {Local} - it would no longer fit the video.",
                    path,
                    remoteDuration,
                    localDuration);
                continue;
            }

            // An audio file has no resolution: when the history does not say which version is on
            // disk (backfilled by the duplicate detection, or re-published with new URLs), only a
            // clearly higher bit rate shows the other one is better. Without this every such track
            // was downloaded again in the best version, even where that was already on disk.
            if (downloaded.Quality == UnknownQuality
                && !(local.AudioBitRate is long localRate && remote.AudioBitRate is long remoteRate && remoteRate > localRate * MinAudioBitRateGain))
            {
                _logger.LogDebug(
                    "Not upgrading the audio track '{Path}': which version is on disk is unknown, and '{Url}' is not measurably better ({Remote} bit/s, the file {Local} bit/s).",
                    path,
                    url,
                    remote.AudioBitRate,
                    local.AudioBitRate);

                // The candidates come best first: a lower one will not be better either.
                break;
            }

            _logger.LogInformation("Upgrading the audio track '{Path}' of '{Title}' to the better quality '{Url}'.", path, item.Title, url);
            var job = NewJob(item, downloaded.Entry, url);
            var track = AudioTrackItem(subscription, path, url, localDuration, remote.FrameRate);
            track.ReplaceFilePath = path;
            job.DownloadItems.Add(track);
            _rejections.Reject(item.Id, QualityUpgradeRejections.UnreachableLifetime);
            return job;
        }

        _rejections.Reject(item.Id, anyReachable ? QualityUpgradeRejections.MismatchLifetime : QualityUpgradeRejections.UnreachableLifetime);
        return null;
    }

    /// <summary>
    /// Finds where an audio track file next to the video can be fetched in the given length.
    /// Tracks derived from the video's URL (ARD's "_sendeton_" pattern) follow the new video URL;
    /// tracks that came from a search result of their own (an original version) are looked up among
    /// this run's results by the item the history recorded for the file.
    /// </summary>
    private async Task<(string? Url, string? ItemId, string Problem)> FindAudioTrackSourceAsync(
        Subscription subscription,
        ResultItemDto videoItem,
        string oldVideoUrl,
        string newVideoUrl,
        string trackPath,
        TimeSpan length,
        double? frameRate,
        RunItems runItems,
        bool onlyBetter,
        CancellationToken cancellationToken)
    {
        var entry = await _historyRepository.GetLatestByDownloadPathAsync(trackPath, subscription.Id).ConfigureAwait(false);
        if (entry is null)
        {
            return (null, null, "was not downloaded by the plugin and cannot be fetched again");
        }

        List<string> candidates;
        string? itemId = null;
        if (entry.ItemId == videoItem.Id)
        {
            var kind = SecondaryAudioUrlHelper.DetectCandidates(oldVideoUrl)
                .FirstOrDefault(c => SameUrl(c.Url, entry.VideoUrl))?.Kind;
            var derived = kind is null ? null : SecondaryAudioUrlHelper.DetectCandidates(newVideoUrl).FirstOrDefault(c => c.Kind == kind)?.Url;
            candidates = derived is null ? new List<string>() : new List<string> { derived };
        }
        else
        {
            var source = runItems.Find(entry.ItemId, trackPath);
            if (source is null)
            {
                return (null, null, "is no longer offered by the broadcaster");
            }

            itemId = source.Id;
            var recordedQuality = FindQuality(source.VideoUrls, entry.VideoUrl);
            candidates = source.VideoUrls
                // A recorded URL that is none of the current ones (re-published) leaves the quality on
                // disk unknown; then the best version of the right length is taken.
                .Where(v => !onlyBetter || recordedQuality is not int q || v.Quality > q)
                .OrderByDescending(v => v.Quality)
                .SelectMany(v => WithZdfMirror(v.Url))
                .ToList();
        }

        foreach (var url in candidates)
        {
            var remote = await _ffmpegService.GetMediaInfoAsync(url, cancellationToken).ConfigureAwait(false);
            if (remote?.Duration is TimeSpan remoteDuration && UpgradeTolerance.IsSameLength(remoteDuration, length, frameRate))
            {
                return (url, itemId, string.Empty);
            }
        }

        return (null, null, "is not available in the new length");
    }

    private void LogNotReplaced(ResultItemDto item, string reason)
    {
        _logger.LogInformation(
            "Not upgrading '{Title}': the better version has another length, so everything would have to be replaced, but {Reason}. Keeping the existing files.",
            item.Title,
            reason);
    }

    /// <summary>
    /// Finds which of the item's URLs is on disk: the best quality index among the URLs the history
    /// recorded for the most recently written file.
    /// </summary>
    private static Downloaded? FindDownloaded(ResultItemDto item, List<DownloadHistoryEntry> entries)
    {
        var path = entries[^1].DownloadPath;
        var matched = entries
            .Where(e => string.Equals(e.DownloadPath, path, StringComparison.Ordinal))
            .Select(e => (Entry: e, Quality: FindQuality(item.VideoUrls, e.VideoUrl)))
            .Where(m => m.Quality is not null)
            .OrderBy(m => m.Quality)
            .Select(m => new Downloaded(m.Entry, m.Quality!.Value))
            .LastOrDefault();

        // None of the recorded URLs is among the item's current ones (re-published with new URLs):
        // the quality on disk is unknown, so every version is a candidate and the measured
        // resolution decides.
        return matched ?? new Downloaded(entries[^1], UnknownQuality);
    }

    /// <summary>
    /// Returns the item's URLs of a higher quality index than the downloaded one, best first, or null
    /// when there is nothing to check: no such URL (the cheap test that spares probing), or the file
    /// is gone.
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

    private static bool SameUrl(string a, string b) =>
        string.Equals(a, b, StringComparison.OrdinalIgnoreCase)
        || (ZdfMirrorHost.TryGetMirrorUrl(a, out var mirror) && string.Equals(mirror, b, StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<string> WithZdfMirror(string url)
    {
        yield return url;
        if (ZdfMirrorHost.TryGetMirrorUrl(url, out var mirror) && mirror is not null)
        {
            yield return mirror;
        }
    }

    private static bool HasExtension(string path, string[] extensions) =>
        extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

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
    /// Builds the download of an audio track file. Its language and kind come from its own name
    /// ("Title.eng.mka", "Title [AD].deu.mka"), which is how it was written in the first place.
    /// </summary>
    private static DownloadItem AudioTrackItem(Subscription subscription, string path, string url, TimeSpan expectedDuration, double? frameRate)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var language = LanguageCodes.Normalize(Path.GetExtension(name).TrimStart('.')) ?? "und";
        return new DownloadItem
        {
            SourceUrl = url,
            DestinationPath = path,
            ExpectedDuration = expectedDuration,
            DurationTolerance = UpgradeTolerance.For(frameRate),
            Language = language,
            IsAudioDescription = name.Contains("[AD]", StringComparison.Ordinal),
            CleanAudioTrackLabel = subscription.Download.CleanAudioTrackLabels,
            JobType = DownloadType.AudioExtraction
        };
    }

    private sealed record Downloaded(DownloadHistoryEntry Entry, int Quality);

    /// <summary>
    /// This run's already downloaded items, findable by id - and by file, for an item re-published
    /// under a new id whose history entry still carries the old one.
    /// </summary>
    private sealed class RunItems
    {
        private readonly Dictionary<string, ResultItemDto> _byId = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ResultItemDto> _byPath = new(StringComparer.Ordinal);

        public RunItems(IEnumerable<KnownDownload> known)
        {
            foreach (var (item, path) in known)
            {
                _byId.TryAdd(item.Id, item);
                if (path is not null)
                {
                    _byPath.TryAdd(path, item);
                }
            }
        }

        public ResultItemDto? Find(string itemId, string path) =>
            _byId.TryGetValue(itemId, out var byId) ? byId : _byPath.GetValueOrDefault(path);

        public (string Url, IReadOnlyList<string> Fallbacks, string? ItemId)? FindByUrl(string url)
        {
            var source = _byId.Values.FirstOrDefault(i => i.VideoUrls.Any(v => SameUrl(v.Url, url) || SameUrl(url, v.Url)));
            return source is null ? null : Best(source);
        }
    }
}
