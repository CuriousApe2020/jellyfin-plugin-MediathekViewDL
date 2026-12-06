using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Helpers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Sync;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using MediaBrowser.Controller;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Handlers;

/// <summary>
/// Synchronises an audio track file the plugin stored next to a video with that video.
/// </summary>
/// <remarks>
/// Earlier versions stored the audio of another language version as ".eng.mka" next to the video
/// without checking how the two line up - a version with a few seconds more at the start ran out of
/// sync. The offset is measured by sound first, from the files on disk; only when that is not clear is
/// the source's picture read from the broadcaster. The track file holds the source's audio unchanged,
/// so it is built into the video moved by the offset without downloading it again; only a differently
/// cut source is downloaded, as a version of its own.
/// </remarks>
public class AudioResyncHandler : IDownloadHandler
{
    private readonly ILogger<AudioResyncHandler> _logger;
    private readonly IFFmpegService _ffmpegService;
    private readonly IConfigurationProvider _configProvider;
    private readonly IServerApplicationPaths _appPaths;
    private readonly IAudioTrackSync _soundSync;
    private readonly ILanguageVersionSync _sync;
    private readonly IAudioTrackEmbedder _embedder;
    private readonly QualityUpgradeRejections _rejections;

    /// <summary>
    /// Initializes a new instance of the <see cref="AudioResyncHandler"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="ffmpegService">The ffmpeg service.</param>
    /// <param name="configProvider">The configuration provider.</param>
    /// <param name="appPaths">The application paths.</param>
    /// <param name="soundSync">Measures the offset by sound, from the files on disk.</param>
    /// <param name="sync">Measures how the source is shifted against the video, by picture.</param>
    /// <param name="embedder">Builds the track into the video.</param>
    /// <param name="rejections">Remembers tracks that could not be measured, so they are not tried every run.</param>
    public AudioResyncHandler(
        ILogger<AudioResyncHandler> logger,
        IFFmpegService ffmpegService,
        IConfigurationProvider configProvider,
        IServerApplicationPaths appPaths,
        IAudioTrackSync soundSync,
        ILanguageVersionSync sync,
        IAudioTrackEmbedder embedder,
        QualityUpgradeRejections rejections)
    {
        _logger = logger;
        _ffmpegService = ffmpegService;
        _configProvider = configProvider;
        _appPaths = appPaths;
        _soundSync = soundSync;
        _sync = sync;
        _embedder = embedder;
        _rejections = rejections;
    }

    /// <summary>
    /// The key under which a track that could not be measured is left alone for a while.
    /// </summary>
    /// <param name="trackPath">The track file.</param>
    /// <returns>The key.</returns>
    public static string RejectionKey(string trackPath) => "resync:" + trackPath;

    /// <inheritdoc />
    public bool CanHandle(DownloadType downloadType) => downloadType == DownloadType.AudioResync;

    /// <inheritdoc />
    public async Task<bool> ExecuteAsync(DownloadItem item, DownloadJob job, IProgress<double> progress, CancellationToken cancellationToken)
    {
        var trackPath = item.ReplaceFilePath ?? item.DestinationPath;
        var language = item.Language ?? "und";
        if (!File.Exists(trackPath) || AudioExtractionHandler.FindVideoNextTo(trackPath) is not string videoPath)
        {
            _logger.LogInformation("Not synchronising '{Track}': it or the video it belongs to is gone.", trackPath);
            return true;
        }

        // The video already holds this language, built in by the plugin (a track check that ran while an
        // upgrade put the file back): the file next to it only doubles it.
        if (await _embedder.ContainsTrackAsync(videoPath, language, item.IsAudioDescription, cancellationToken).ConfigureAwait(false))
        {
            File.Delete(trackPath);
            item.DestinationPath = EmbeddedAudioTrack.HistoryPath(videoPath, language);
            _logger.LogInformation("Removed '{Track}': '{Video}' already holds that language, built in and in sync.", trackPath, videoPath);
            return true;
        }

        // 1. By sound, from the files on disk: music and effects are the same in every language.
        //    Nothing is downloaded, and it works for programmes no longer in the Mediathek.
        var bySound = await _soundSync.MeasureAsync(videoPath, trackPath, cancellationToken).ConfigureAwait(false);
        if (bySound.Kind == SyncKind.Constant)
        {
            return await BuildInAsync(item, videoPath, trackPath, language, bySound.Offset, cancellationToken).ConfigureAwait(false);
        }

        // 2. By picture, read from the broadcaster in short stretches - only when sound was not clear
        //    and the source is still offered.
        if (string.IsNullOrWhiteSpace(item.SourceUrl))
        {
            _logger.LogInformation("Leaving '{Track}' as it is for now: its sound did not line up clearly with '{Video}', and its source is no longer offered.", trackPath, videoPath);
            _rejections.Reject(RejectionKey(trackPath), QualityUpgradeRejections.MismatchLifetime);
            return true;
        }

        var verdict = await _sync.MeasureAsync(videoPath, item.SourceUrl, LanguageVersionSync.NetworkWindow, cancellationToken).ConfigureAwait(false);
        switch (verdict.Kind)
        {
            case SyncKind.Constant:
                return await BuildInAsync(item, videoPath, trackPath, language, verdict.Offset, cancellationToken).ConfigureAwait(false);
            case SyncKind.DifferentEdit:
                return await KeepAsVersionAsync(item, videoPath, trackPath, language, progress, cancellationToken).ConfigureAwait(false);
            default:
                _logger.LogInformation("Leaving '{Track}' as it is for now: how its source lines up with '{Video}' could not be measured.", trackPath, videoPath);
                _rejections.Reject(RejectionKey(trackPath), QualityUpgradeRejections.MismatchLifetime);
                return true;
        }
    }

    private async Task<bool> BuildInAsync(DownloadItem item, string videoPath, string trackPath, string language, double offset, CancellationToken cancellationToken)
    {
        var outputPath = TempFileHelper.GetTempFilePath(videoPath, ".mkv", _configProvider, _appPaths, _logger);
        try
        {
            var request = new EmbedAudioRequest(
                videoPath,
                trackPath,
                item.SourceUrl,
                outputPath,
                offset,
                language,
                IsOriginal: language != "deu",
                item.IsAudioDescription,
                item.CleanAudioTrackLabel);
            using (await VideoFileLock.AcquireAsync(videoPath, cancellationToken).ConfigureAwait(false))
            {
                if (!await _embedder.EmbedAsync(request, cancellationToken).ConfigureAwait(false))
                {
                    return false;
                }

                FileReplacement.Replace(outputPath, videoPath);
            }

            File.Delete(trackPath);
            item.DestinationPath = EmbeddedAudioTrack.HistoryPath(videoPath, language);
            if (Math.Abs(offset) < 0.045)
            {
                // Within about a frame: below what anyone hears, and below what measuring tells apart.
                _logger.LogInformation("'{Track}' was in sync (within {Offset:0.000} s); built it into '{Video}'.", trackPath, Math.Abs(offset), videoPath);
            }
            else
            {
                _logger.LogInformation("'{Track}' was out of sync; built it into '{Video}' moved by {Offset:0.000} s to fit the picture.", trackPath, videoPath, -offset);
            }

            return true;
        }
        finally
        {
            if (File.Exists(outputPath))
            {
                File.Delete(outputPath);
            }
        }
    }

    private async Task<bool> KeepAsVersionAsync(DownloadItem item, string videoPath, string trackPath, string language, IProgress<double> progress, CancellationToken cancellationToken)
    {
        // The best version of the language version, else what the track came from.
        var url = item.FallbackSourceUrls is { Count: > 0 } fallbacks ? fallbacks[0] : item.SourceUrl;
        var versionPath = EmbeddedAudioTrack.LanguageVersionPath(videoPath, language, item.IsAudioDescription);
        var tempPath = TempFileHelper.GetTempFilePath(versionPath, ".mkv", _configProvider, _appPaths, _logger);
        try
        {
            var readRate = _configProvider.Configuration.Download.ReadRate;
            if (!await _ffmpegService.DownloadFileAsync(url, tempPath, readRate, progress, cancellationToken, language, item.CleanAudioTrackLabel).ConfigureAwait(false))
            {
                return false;
            }

            File.Move(tempPath, versionPath, overwrite: true);
            File.Delete(trackPath);
            item.DestinationPath = versionPath;
            _logger.LogInformation(
                "'{Track}' could not be in sync - its source is cut differently from '{Video}'. Replaced it by the language version as a video of its own, '{Version}'.",
                trackPath,
                videoPath,
                versionPath);
            return true;
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }
}
