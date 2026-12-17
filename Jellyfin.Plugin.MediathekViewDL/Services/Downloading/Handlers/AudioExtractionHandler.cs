using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Helpers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Sync;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using MediaBrowser.Controller;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Handlers;

/// <summary>
/// Handler for extracting audio directly from a video URL via FFmpeg.
/// </summary>
public class AudioExtractionHandler : IDownloadHandler
{
    private readonly ILogger<AudioExtractionHandler> _logger;
    private readonly IFFmpegService _ffmpegService;
    private readonly IConfigurationProvider _configProvider;
    private readonly IServerApplicationPaths _appPaths;
    private readonly QualityUpgradeRejections _upgradeRejections;
    private readonly ILanguageVersionSync _sync;
    private readonly IAudioTrackSync _soundSync;
    private readonly IAudioTrackEmbedder _embedder;

    /// <summary>
    /// Initializes a new instance of the <see cref="AudioExtractionHandler"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="ffmpegService">The ffmpeg service.</param>
    /// <param name="configProvider">The configuration provider.</param>
    /// <param name="appPaths">The application paths.</param>
    /// <param name="upgradeRejections">Quality upgrades turned down recently.</param>
    /// <param name="sync">Measures how a language version is shifted against the video.</param>
    /// <param name="embedder">Builds a language version's audio into the video.</param>
    /// <param name="soundSync">Measures the offset by sound when the picture cannot tell.</param>
    public AudioExtractionHandler(
        ILogger<AudioExtractionHandler> logger,
        IFFmpegService ffmpegService,
        IConfigurationProvider configProvider,
        IServerApplicationPaths appPaths,
        QualityUpgradeRejections upgradeRejections,
        ILanguageVersionSync sync,
        IAudioTrackEmbedder embedder,
        IAudioTrackSync soundSync)
    {
        _logger = logger;
        _ffmpegService = ffmpegService;
        _configProvider = configProvider;
        _appPaths = appPaths;
        _upgradeRejections = upgradeRejections;
        _sync = sync;
        _embedder = embedder;
        _soundSync = soundSync;
    }

    /// <inheritdoc />
    public bool CanHandle(DownloadType downloadType)
    {
        return downloadType == DownloadType.AudioExtraction;
    }

    /// <inheritdoc />
    public async Task<bool> ExecuteAsync(DownloadItem item, DownloadJob job, IProgress<double> progress, CancellationToken cancellationToken)
    {
        // A same-length quality upgrade replaces an existing track file in place; everything else is
        // synchronised to the video it belongs to.
        if (item.ReplaceFilePath is null)
        {
            if (FindVideo(item, job) is string videoPath)
            {
                return await AddSynchronisedAsync(item, job, videoPath, progress, cancellationToken).ConfigureAwait(false);
            }

            // The job's own video did not arrive: a track stored without it could not be synchronised
            // later (the next run would find the file and skip it). Fail, so the next run does both.
            var jobVideo = job.DownloadItems.FirstOrDefault(i => i.JobType == DownloadType.FFmpegDownload)?.DestinationPath;
            if (jobVideo is not null && !File.Exists(jobVideo))
            {
                _logger.LogWarning("Not adding the audio '{Path}': the video '{Video}' it belongs to was not downloaded.", item.DestinationPath, jobVideo);
                return false;
            }
        }

        if (item.ReplaceFilePath is not null && !File.Exists(item.ReplaceFilePath))
        {
            // The track file this upgrade was to replace is gone - built into the video by a track
            // check meanwhile, or removed. A new file next to the video would add the language twice.
            _logger.LogInformation("Not upgrading '{Path}': the file is gone (built into the video meanwhile, or removed).", item.ReplaceFilePath);
            return true;
        }

        _logger.LogInformation("Extracting audio for '{Title}' to '{Path}'.", job.Title, item.DestinationPath);
        var tempPath = TempFileHelper.GetTempFilePath(item.DestinationPath, ".mka", _configProvider, _appPaths, _logger);
        try
        {
            var itemInfo = job.ItemInfo;
            var hasPerItemLanguage = !string.IsNullOrWhiteSpace(item.Language);
            var languageCode = hasPerItemLanguage ? item.Language! : itemInfo.Language;
            var isAudioDescription = hasPerItemLanguage ? item.IsAudioDescription : itemInfo.HasAudiodescription;
            var res = await _ffmpegService.ExtractAudioFromWebAsync(
                item.SourceUrl,
                tempPath,
                languageCode,
                languageCode != "deu",
                isAudioDescription,
                item.CleanAudioTrackLabel,
                progress,
                cancellationToken).ConfigureAwait(false);

            if (!res)
            {
                return false;
            }

            if (item.ReplaceFilePath is not null)
            {
                return await ReplaceAsync(item, job, tempPath, cancellationToken).ConfigureAwait(false);
            }

            File.Move(tempPath, item.DestinationPath);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            // Reported and acted on by the DownloadManager, which aborts the rest of the job:
            // every remaining item writes into the same directory and would fail identically.
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Downloads cancelled by the user: the DownloadManager stops the job. Not an error.
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to extract or move audio file for {DestinationPath}", item.DestinationPath);
            return false;
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to delete temporary audio file {TempPath}", tempPath);
                }
            }
        }
    }

    /// <summary>
    /// The video the track belongs to: the one this job downloaded, else a video next to the track
    /// whose name the track's name starts with ("Film.mkv" for "Film.eng.mka"). Only Matroska files:
    /// the track is built into them.
    /// </summary>
    /// <param name="item">The audio item.</param>
    /// <param name="job">Its job.</param>
    /// <returns>The video, or null when there is none to build the track into.</returns>
    internal static string? FindVideo(DownloadItem item, DownloadJob job)
    {
        // Two versions on disk being merged: the German one named by the plan.
        if (job.ReplacementTarget is { } target)
        {
            return IsMatroska(target) && File.Exists(target) ? target : null;
        }

        var downloaded = job.DownloadItems.FirstOrDefault(i => i.JobType == DownloadType.FFmpegDownload)?.DestinationPath;
        if (downloaded is not null)
        {
            return IsMatroska(downloaded) && File.Exists(downloaded) ? downloaded : null;
        }

        return FindVideoNextTo(item.DestinationPath);
    }

    /// <summary>
    /// The Matroska video next to a track file whose name the track's name starts with
    /// ("Film.mkv" for "Film.eng.mka").
    /// </summary>
    /// <param name="trackPath">The track file (need not exist).</param>
    /// <returns>The video, or null when there is none.</returns>
    internal static string? FindVideoNextTo(string trackPath)
    {
        var directory = Path.GetDirectoryName(trackPath);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
        {
            return null;
        }

        // "Film.eng.mka", and "Film [AD].deu.mka" for an audio description.
        var trackName = Path.GetFileName(trackPath);
        var trackLanguage = LanguageOf(trackName);
        var isAudioDescription = trackName.Contains(" [AD]", StringComparison.Ordinal);

        // With "Film.mkv" (German) and "Film.eng.mkv" side by side, "Film.eng.mka" matches both names;
        // it belongs to the German one - in the English one it would only be the same audio twice. An
        // audio description goes with the video in its own language.
        return Directory.EnumerateFiles(directory, "*.mkv")
            .Where(v => trackName.StartsWith(Path.GetFileNameWithoutExtension(v) + ".", StringComparison.Ordinal)
                || trackName.StartsWith(Path.GetFileNameWithoutExtension(v) + " [", StringComparison.Ordinal))
            .OrderBy(v => string.Equals(VideoLanguageOf(v), trackLanguage, StringComparison.OrdinalIgnoreCase) == isAudioDescription ? 0 : 1)
            .ThenByDescending(v => v.Length)
            .FirstOrDefault();
    }

    /// <summary>
    /// Tells whether a source is a file on disk rather than an address to download from.
    /// </summary>
    /// <param name="source">The source.</param>
    /// <returns>True for an existing local file.</returns>
    internal static bool IsLocalFile(string source) =>
        Path.IsPathFullyQualified(source) && !source.Contains("://", StringComparison.Ordinal) && File.Exists(source);

    /// <summary>
    /// The language a video file is named for: "Film.eng.mkv" is English, "Film.mkv" German.
    /// </summary>
    /// <param name="videoPath">The video.</param>
    /// <returns>The normalized language.</returns>
    internal static string VideoLanguageOf(string videoPath) =>
        LanguageCodes.Normalize(Path.GetExtension(Path.GetFileNameWithoutExtension(videoPath)).TrimStart('.')) ?? "deu";

    /// <summary>
    /// The language a track file is named for: "Film.eng.mka" is English.
    /// </summary>
    /// <param name="trackName">The track file.</param>
    /// <returns>The normalized language, or null when the name gives none.</returns>
    internal static string? LanguageOf(string trackName) =>
        LanguageCodes.Normalize(Path.GetExtension(Path.GetFileNameWithoutExtension(trackName)).TrimStart('.'));

    private static bool IsMatroska(string path) => string.Equals(Path.GetExtension(path), ".mkv", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Downloads the language version, measures how it is shifted against the video and then either
    /// builds its audio into the video, moved by that offset, or - when the versions are cut
    /// differently or the shift cannot be measured - keeps it as a version of its own next to the
    /// video. Either way every wanted language ends up in sync with a picture.
    /// </summary>
    private async Task<bool> AddSynchronisedAsync(DownloadItem item, DownloadJob job, string videoPath, IProgress<double> progress, CancellationToken cancellationToken)
    {
        var languageCode = string.IsNullOrWhiteSpace(item.Language) ? job.ItemInfo.Language : item.Language!;
        var isAudioDescription = string.IsNullOrWhiteSpace(item.Language) ? job.ItemInfo.HasAudiodescription : item.IsAudioDescription;
        // Already done by an earlier run (e.g. after the history was reset): nothing to add twice.
        var versionPath = EmbeddedAudioTrack.LanguageVersionPath(videoPath, languageCode, isAudioDescription);
        if (File.Exists(versionPath))
        {
            item.DestinationPath = versionPath;
            return true;
        }

        if (await _embedder.ContainsTrackAsync(videoPath, languageCode, isAudioDescription, cancellationToken).ConfigureAwait(false))
        {
            _logger.LogDebug("'{Video}' already holds the '{Language}' audio the plugin built in.", videoPath, languageCode);
            item.DestinationPath = EmbeddedAudioTrack.HistoryPath(videoPath, languageCode);
            return true;
        }

        // Built in earlier as undetermined, its language known now: name it instead of downloading the
        // same audio again and holding it twice.
        if (await _embedder.RetagUndefinedAsync(videoPath, languageCode, isAudioDescription, cancellationToken).ConfigureAwait(false))
        {
            item.DestinationPath = EmbeddedAudioTrack.HistoryPath(videoPath, languageCode);
            return true;
        }

        // A video already on disk (the version a German one takes the place of) is used where it is.
        var isLocalSource = IsLocalFile(item.SourceUrl);
        var sourcePath = isLocalSource ? item.SourceUrl : TempFileHelper.GetTempFilePath(videoPath, ".mkv", _configProvider, _appPaths, _logger);
        var outputPath = TempFileHelper.GetTempFilePath(videoPath, ".mkv", _configProvider, _appPaths, _logger);
        try
        {
            if (isLocalSource)
            {
                _logger.LogInformation("Synchronising the '{Language}' audio of '{Source}' with '{Video}'.", languageCode, sourcePath, videoPath);
            }
            else
            {
                _logger.LogInformation("Downloading the language version '{Language}' of '{Title}' to synchronise it with '{Video}'.", languageCode, job.Title, videoPath);
                var readRate = _configProvider.Configuration.Download.ReadRate;
                if (!await _ffmpegService.DownloadFileAsync(item.SourceUrl, sourcePath, readRate, progress, cancellationToken, languageCode, item.CleanAudioTrackLabel).ConfigureAwait(false))
                {
                    return false;
                }
            }

            var source = await _ffmpegService.GetMediaInfoAsync(sourcePath, cancellationToken).ConfigureAwait(false);
            if (source?.Height is null)
            {
                // An audio-only source has no picture to compare: stored next to the video as before.
                _logger.LogInformation("'{Url}' has no picture to synchronise by; storing its audio as '{Path}'.", item.SourceUrl, item.DestinationPath);
                var extracted = await _ffmpegService.RetagAudioLanguageAsync(sourcePath, outputPath, languageCode, languageCode != "deu", cancellationToken).ConfigureAwait(false);
                if (!extracted)
                {
                    return false;
                }

                File.Move(outputPath, item.DestinationPath, overwrite: true);
                return true;
            }

            var verdict = await _sync.MeasureAsync(videoPath, sourcePath, cancellationToken).ConfigureAwait(false);
            if (verdict.Kind == SyncKind.Unknown)
            {
                // Too few scene cuts to tell (a static scene, a concert): the sound may still line up.
                // A different edit found by picture is never overruled.
                var bySound = await _soundSync.MeasureAsync(videoPath, sourcePath, cancellationToken).ConfigureAwait(false);
                if (bySound.Kind == SyncKind.Constant)
                {
                    verdict = bySound;
                }
            }

            if (verdict.Kind == SyncKind.Constant)
            {
                var request = new EmbedAudioRequest(
                    videoPath,
                    sourcePath,
                    item.SourceUrl,
                    outputPath,
                    verdict.Offset,
                    languageCode,
                    IsOriginal: languageCode != "deu",
                    isAudioDescription,
                    item.CleanAudioTrackLabel);
                using (await VideoFileLock.AcquireAsync(videoPath, cancellationToken).ConfigureAwait(false))
                {
                    if (!await _embedder.EmbedAsync(request, cancellationToken).ConfigureAwait(false))
                    {
                        return false;
                    }

                    FileReplacement.Replace(outputPath, videoPath);
                }

                item.DestinationPath = EmbeddedAudioTrack.HistoryPath(videoPath, languageCode);
                if (Math.Abs(verdict.Offset) < 0.045)
                {
                    // Within about a frame (also "-0.000"): below what anyone hears or measuring tells apart.
                    _logger.LogInformation(
                        "Built the '{Language}' audio of '{Title}' into '{Video}'; it was in sync (within {Offset:0.000} s).",
                        languageCode,
                        job.Title,
                        videoPath,
                        Math.Abs(verdict.Offset));
                }
                else
                {
                    _logger.LogInformation(
                        "Built the '{Language}' audio of '{Title}' into '{Video}', moved by {Offset:0.000} s to fit the picture.",
                        languageCode,
                        job.Title,
                        videoPath,
                        -verdict.Offset);
                }

                return true;
            }

            File.Move(sourcePath, versionPath, overwrite: true);
            item.DestinationPath = versionPath;
            _logger.LogInformation(
                "Kept the '{Language}' version of '{Title}' as a video of its own, '{Path}': {Reason}.",
                languageCode,
                job.Title,
                versionPath,
                verdict.Kind == SyncKind.DifferentEdit ? "it is cut differently, its audio would not stay in sync" : "its shift against the video could not be measured");
            return true;
        }
        finally
        {
            foreach (var temp in isLocalSource ? new[] { outputPath } : new[] { sourcePath, outputPath })
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
        }
    }

    /// <summary>
    /// Puts a better-quality audio track in place of the old file, after checking its length once more.
    /// </summary>
    /// <returns>True if the old file was replaced; false leaves it untouched.</returns>
    private async Task<bool> ReplaceAsync(DownloadItem item, DownloadJob job, string extractedPath, CancellationToken cancellationToken)
    {
        if (item.ExpectedDuration is TimeSpan expected)
        {
            var info = await _ffmpegService.GetMediaInfoAsync(extractedPath, cancellationToken).ConfigureAwait(false);
            if (info?.Duration is not TimeSpan actual || (actual - expected).Duration() > (item.DurationTolerance ?? UpgradeTolerance.For(null)))
            {
                _logger.LogWarning(
                    "Not replacing '{Path}': the better-quality track is {Actual} long, the file on disk {Expected}. Keeping the existing file.",
                    item.ReplaceFilePath,
                    info?.Duration,
                    expected);
                _upgradeRejections.Reject(job.ItemId, QualityUpgradeRejections.MismatchLifetime);
                return false;
            }
        }

        FileReplacement.Replace(extractedPath, item.DestinationPath);
        _logger.LogInformation("Replaced '{Path}' with the better quality.", item.DestinationPath);
        return true;
    }
}
