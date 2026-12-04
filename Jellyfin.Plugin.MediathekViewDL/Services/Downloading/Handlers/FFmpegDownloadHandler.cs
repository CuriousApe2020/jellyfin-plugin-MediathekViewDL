using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Helpers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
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
            if (info?.Duration is not TimeSpan actual || (actual - expected).Duration() > QualityUpgradeService.MaxDurationDifference)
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

        var replacement = downloadedPath;
        var muxedPath = TempFileHelper.GetTempFilePath(item.DestinationPath, ".mkv", _configProvider, _appPaths, _logger);
        try
        {
            if (await HasStreamsToKeepAsync(oldPath, cancellationToken).ConfigureAwait(false))
            {
                // Video and audio from the new download, subtitles and attachments (e.g. fonts for
                // styled subtitles) from the old file - all copied, nothing re-encoded. The lengths
                // match, so embedded subtitles stay in sync.
                string[] args =
                [
                    "-y",
                    "-i", downloadedPath,
                    "-i", oldPath,
                    "-map", "0:v",
                    "-map", "0:a?",
                    "-map", "1:s?",
                    "-map", "1:t?",
                    "-map_metadata", "0",
                    "-c", "copy",
                    muxedPath
                ];

                var result = await _ffmpegService.ExecuteFFmpegAsync(args, cancellationToken).ConfigureAwait(false);
                if (result.ExitCode != 0 || !File.Exists(muxedPath))
                {
                    _logger.LogWarning(
                        "Not replacing '{Path}': its embedded subtitles could not be carried over to the better quality (ffmpeg exit code {ExitCode}). Keeping the existing file.",
                        oldPath,
                        result.ExitCode);
                    return false;
                }

                replacement = muxedPath;
            }

            var backupPath = oldPath + ".mvdl-old";
            File.Move(oldPath, backupPath, overwrite: true);
            try
            {
                File.Move(replacement, item.DestinationPath);
            }
            catch
            {
                File.Move(backupPath, oldPath, overwrite: true);
                throw;
            }

            File.Delete(backupPath);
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

    /// <summary>
    /// Checks whether a file holds subtitle or attachment streams that a replacement must keep.
    /// </summary>
    private async Task<bool> HasStreamsToKeepAsync(string path, CancellationToken cancellationToken)
    {
        string[] args =
        [
            "-v", "error",
            "-show_entries", "stream=codec_type",
            "-of", "csv=p=0",
            path
        ];

        var result = await _ffmpegService.ExecuteFFmpegAsync(args, cancellationToken, useProbe: true).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            // Unknown contents: carry over whatever is there rather than risk dropping something.
            return true;
        }

        return result.Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(type => string.Equals(type, "subtitle", StringComparison.OrdinalIgnoreCase)
                || string.Equals(type, "attachment", StringComparison.OrdinalIgnoreCase));
    }
}
