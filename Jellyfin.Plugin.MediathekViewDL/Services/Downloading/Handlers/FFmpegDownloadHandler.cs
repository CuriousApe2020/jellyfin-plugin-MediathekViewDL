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
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using MediaBrowser.Controller;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Handlers;

/// <summary>
/// Handler for downloading video files via FFmpeg.
/// Supports both regular HTTP URLs and M3U8/HLS streams.
/// </summary>
public class FFmpegDownloadHandler : IDownloadHandler
{
    private readonly ILogger<FFmpegDownloadHandler> _logger;
    private readonly IFFmpegService _ffmpegService;
    private readonly IConfigurationProvider _configProvider;
    private readonly IServerApplicationPaths _appPaths;
    private readonly QualityUpgradeRejections _upgradeRejections;

    /// <summary>
    /// Initializes a new instance of the <see cref="FFmpegDownloadHandler"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="ffmpegService">The ffmpeg service.</param>
    /// <param name="configProvider">The configuration provider.</param>
    /// <param name="appPaths">The application paths.</param>
    /// <param name="upgradeRejections">Quality upgrades turned down recently.</param>
    public FFmpegDownloadHandler(
        ILogger<FFmpegDownloadHandler> logger,
        IFFmpegService ffmpegService,
        IConfigurationProvider configProvider,
        IServerApplicationPaths appPaths,
        QualityUpgradeRejections upgradeRejections)
    {
        _logger = logger;
        _ffmpegService = ffmpegService;
        _configProvider = configProvider;
        _appPaths = appPaths;
        _upgradeRejections = upgradeRejections;
    }

    /// <inheritdoc />
    public bool CanHandle(DownloadType downloadType)
    {
        return downloadType == DownloadType.FFmpegDownload;
    }

    /// <inheritdoc />
    public async Task<bool> ExecuteAsync(DownloadItem item, DownloadJob job, IProgress<double> progress, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Downloading video for '{Title}' from '{Url}' to '{Path}'.", job.Title, item.SourceUrl, item.DestinationPath);
        var tempPath = TempFileHelper.GetTempFilePath(item.DestinationPath, ".mkv", _configProvider, _appPaths, _logger);
        try
        {
            var readRate = _configProvider.Configuration.Download.ReadRate;
            var audioLanguageCode = string.IsNullOrWhiteSpace(job.ItemInfo.Language) ? "deu" : job.ItemInfo.Language;
            var res = await _ffmpegService.DownloadFileAsync(item.SourceUrl, tempPath, readRate, progress, cancellationToken, audioLanguageCode, item.CleanAudioTrackLabel, job.MediaMetadata).ConfigureAwait(false);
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
            _logger.LogError(ex, "Failed to download or move video file for {DestinationPath}", item.DestinationPath);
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
                    _logger.LogWarning(ex, "Failed to delete temporary video file {TempPath}", tempPath);
                }
            }
        }
    }

    /// <summary>
    /// Puts a quality upgrade in place of the file it replaces. Checks the length of the finished
    /// download once more (the stream was only probed before), carries over the subtitle and
    /// attachment streams embedded in the old file, and only then swaps the files - with the old one
    /// kept as a backup until the new one is in place.
    /// </summary>
    /// <returns>True if the old file was replaced; false leaves it untouched.</returns>
    private async Task<bool> ReplaceAsync(DownloadItem item, DownloadJob job, string downloadedPath, CancellationToken cancellationToken)
    {
        var oldPath = item.ReplaceFilePath!;
        if (!File.Exists(oldPath))
        {
            _logger.LogWarning("'{Path}' was to be replaced by a better quality but is gone; storing the new file in its place.", oldPath);
            File.Move(downloadedPath, item.DestinationPath);
            return true;
        }

        if (item.ExpectedDuration is TimeSpan expected)
        {
            var info = await _ffmpegService.GetMediaInfoAsync(downloadedPath, cancellationToken).ConfigureAwait(false);
            if (info?.Duration is not TimeSpan actual || (actual - expected).Duration() > (item.DurationTolerance ?? UpgradeTolerance.For(null)))
            {
                _logger.LogWarning(
                    "Not replacing '{Path}': the better-quality download is {Actual} long, the file on disk {Expected}. Keeping the existing file.",
                    oldPath,
                    info?.Duration,
                    expected);
                _upgradeRejections.Reject(job.ItemId, QualityUpgradeRejections.MismatchLifetime);
                return false;
            }
        }

        // Read, merged and swapped in one go: a track check building into the same file in a parallel
        // job would otherwise be lost, or lose this upgrade.
        using var hold = await VideoFileLock.AcquireAsync(oldPath, cancellationToken).ConfigureAwait(false);
        var oldProbe = await _ffmpegService.ExecuteFFmpegAsync(UpgradeStreamMerge.ProbeArguments(oldPath), cancellationToken, useProbe: true).ConfigureAwait(false);
        var newProbe = await _ffmpegService.ExecuteFFmpegAsync(UpgradeStreamMerge.ProbeArguments(downloadedPath), cancellationToken, useProbe: true).ConfigureAwait(false);
        if (oldProbe.ExitCode != 0 || newProbe.ExitCode != 0)
        {
            // Without knowing what the old file holds, replacing it could drop something.
            _logger.LogWarning("Not replacing '{Path}': its streams could not be listed. Keeping the existing file.", oldPath);
            return false;
        }

        var replacement = downloadedPath;
        var muxedPath = TempFileHelper.GetTempFilePath(item.DestinationPath, ".mkv", _configProvider, _appPaths, _logger);
        try
        {
            // Video and audio from the new download; subtitles, attachments and audio tracks in other
            // languages from the old file - all copied, nothing re-encoded. The lengths match, so
            // embedded subtitles stay in sync.
            // The tracks the plugin built in are told by their tags, which the list above leaves out.
            var pluginTracks = (await VideoTracks.ListAsync(_ffmpegService, oldPath, cancellationToken).ConfigureAwait(false) ?? [])
                .Where(t => t.IsPluginTrack)
                .Select(t => t.Index)
                .ToHashSet();
            var args = UpgradeStreamMerge.BuildArguments(
                UpgradeStreamMerge.Parse(newProbe.Output),
                UpgradeStreamMerge.Parse(oldProbe.Output).Select(t => pluginTracks.Contains(t.Index) ? t with { IsPluginTrack = true } : t).ToList(),
                downloadedPath,
                oldPath,
                muxedPath);
            if (args is not null)
            {
                var result = await _ffmpegService.ExecuteFFmpegAsync(args, cancellationToken).ConfigureAwait(false);
                if (result.ExitCode != 0 || !File.Exists(muxedPath))
                {
                    _logger.LogWarning(
                        "Not replacing '{Path}': its embedded subtitles and tracks could not be carried over to the better quality (ffmpeg exit code {ExitCode}). Keeping the existing file.",
                        oldPath,
                        result.ExitCode);
                    return false;
                }

                replacement = muxedPath;
            }

            FileReplacement.Replace(replacement, item.DestinationPath);
            _logger.LogInformation("Replaced '{Path}' with the better quality.", item.DestinationPath);
            return true;
        }
        finally
        {
            if (File.Exists(muxedPath))
            {
                File.Delete(muxedPath);
            }
        }
    }
}
