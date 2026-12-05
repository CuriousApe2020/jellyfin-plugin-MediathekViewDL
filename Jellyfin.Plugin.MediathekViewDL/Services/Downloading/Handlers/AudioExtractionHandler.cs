using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Helpers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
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

    /// <summary>
    /// Initializes a new instance of the <see cref="AudioExtractionHandler"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="ffmpegService">The ffmpeg service.</param>
    /// <param name="configProvider">The configuration provider.</param>
    /// <param name="appPaths">The application paths.</param>
    /// <param name="upgradeRejections">Quality upgrades turned down recently.</param>
    public AudioExtractionHandler(
        ILogger<AudioExtractionHandler> logger,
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
        return downloadType == DownloadType.AudioExtraction;
    }

    /// <inheritdoc />
    public async Task<bool> ExecuteAsync(DownloadItem item, DownloadJob job, IProgress<double> progress, CancellationToken cancellationToken)
    {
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
