using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Handlers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Helpers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading;

/// <summary>
/// Service responsible for executing download jobs.
/// </summary>
public class DownloadManager : IDownloadManager
{
    private readonly ILogger<DownloadManager> _logger;
    private readonly INfoService _nfoService;
    private readonly IEnumerable<IDownloadHandler> _downloadHandlers;
    private readonly IUrlValidationService _urlValidationService;
    private readonly IHlsLiveStreamDetector _liveStreamDetector;
    private readonly IFFmpegService _ffmpegService;

    /// <summary>
    /// Initializes a new instance of the <see cref="DownloadManager"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="nfoService">The NFO service.</param>
    /// <param name="downloadHandlers">The download handlers.</param>
    /// <param name="urlValidationService">The URL validation service.</param>
    /// <param name="liveStreamDetector">Tells HLS recordings apart from live streams.</param>
    /// <param name="ffmpegService">Probes the files of a whole-episode replacement before they are swapped in.</param>
    public DownloadManager(
        ILogger<DownloadManager> logger,
        INfoService nfoService,
        IEnumerable<IDownloadHandler> downloadHandlers,
        IUrlValidationService urlValidationService,
        IHlsLiveStreamDetector liveStreamDetector,
        IFFmpegService ffmpegService)
    {
        _logger = logger;
        _nfoService = nfoService;
        _downloadHandlers = downloadHandlers;
        _urlValidationService = urlValidationService;
        _liveStreamDetector = liveStreamDetector;
        _ffmpegService = ffmpegService;
    }

    /// <summary>
    /// Executes a single download job.
    /// </summary>
    /// <param name="job">The job to execute.</param>
    /// <param name="progress">The progress reporter.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The result of the download job with per-item details.</returns>
    public async Task<DownloadJobResult> ExecuteJobAsync(DownloadJob job, IProgress<double> progress, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Starting download job for '{Title}'.", job.Title);
        return job.ReplaceAsBundle
            ? await ExecuteBundleAsync(job, progress, cancellationToken).ConfigureAwait(false)
            : await ExecuteItemsAsync(job, progress, cancellationToken).ConfigureAwait(false);
    }

    private async Task<DownloadJobResult> ExecuteItemsAsync(DownloadJob job, IProgress<double> progress, CancellationToken cancellationToken)
    {
        var overallSuccess = true;
        var cancelled = false;
        var notWritable = false;
        var liveStream = false;
        var itemResults = new List<DownloadItemResult>();

        foreach (var item in job.DownloadItems)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                break;
            }

            _logger.LogInformation("Processing download item: {Type} -> {Path}", item.JobType, item.DestinationPath);

            // A quality upgrade writes over its own destination on purpose.
            if (item.ReplaceFilePath is null && File.Exists(item.DestinationPath))
            {
                _logger.LogDebug("File '{Path}' already exists. Skipping download.", item.DestinationPath);
                itemResults.Add(new DownloadItemResult
                {
                    DestinationPath = item.DestinationPath,
                    JobType = item.JobType,
                    Success = true,
                    Skipped = true
                });
                continue;
            }

            try
            {
                if (!await TryResolveValidUrlAsync(item, cancellationToken).ConfigureAwait(false))
                {
                    _logger.LogError("Invalid URL: {Url}", item.SourceUrl);
                    overallSuccess = false;
                    itemResults.Add(new DownloadItemResult
                    {
                        DestinationPath = item.DestinationPath,
                        JobType = item.JobType,
                        Success = false,
                        ErrorMessage = $"Ungültige URL: {item.SourceUrl}"
                    });
                    continue;
                }

                if (await IsLiveStreamAsync(item, cancellationToken).ConfigureAwait(false))
                {
                    liveStream = true;
                    itemResults.Add(ReportLiveStream(job, item));
                    break;
                }
            }
            catch (OperationCanceledException)
            {
                // A cancelled job is not a failed URL. Without this the general handler below
                // swallowed the cancellation, logged it at error level as if the broadcaster had
                // gone away, and carried on validating every remaining item of the job.
                cancelled = true;
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "URL validation failed for {Url}", item.SourceUrl);
                overallSuccess = false;
                itemResults.Add(new DownloadItemResult
                {
                    DestinationPath = item.DestinationPath,
                    JobType = item.JobType,
                    Success = false,
                    ErrorMessage = $"URL-Validierung fehlgeschlagen: {ex.Message}"
                });
                continue;
            }

            var directory = Path.GetDirectoryName(item.DestinationPath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                try
                {
                    Directory.CreateDirectory(directory);
                }
                catch (UnauthorizedAccessException ex)
                {
                    notWritable = true;
                    itemResults.Add(ReportNotWritable(job, item, directory, ex.Message));
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to create directory '{Directory}'.", directory);
                    overallSuccess = false;
                    itemResults.Add(new DownloadItemResult
                    {
                        DestinationPath = item.DestinationPath,
                        JobType = item.JobType,
                        Success = false,
                        ErrorMessage = $"Verzeichnis konnte nicht erstellt werden: {ex.Message}"
                    });
                    continue;
                }
            }

            // Asked before the handler runs, not after it failed: ffmpeg reports a non-writable
            // output directory as an ordinary non-zero exit code, so without this a permission
            // problem looked exactly like an unreachable broadcaster - and only surfaced after a
            // full transfer attempt.
            if (!string.IsNullOrEmpty(directory))
            {
                var writeFailure = TargetDirectoryAccess.GetWriteFailure(directory);
                if (writeFailure != null)
                {
                    notWritable = true;
                    itemResults.Add(ReportNotWritable(job, item, directory, writeFailure));
                    break;
                }
            }

            var handler = _downloadHandlers.FirstOrDefault(h => h.CanHandle(item.JobType));
            if (handler != null)
            {
                bool itemSuccess;
                try
                {
                    itemSuccess = await handler.ExecuteAsync(item, job, progress, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                    break;
                }
                catch (UnauthorizedAccessException ex)
                {
                    // The probe above catches the common case up front; this covers a write that
                    // only fails later, e.g. an existing file owned by somebody else.
                    notWritable = true;
                    itemResults.Add(ReportNotWritable(job, item, directory, ex.Message));
                    break;
                }

                overallSuccess &= itemSuccess;
                itemResults.Add(new DownloadItemResult
                {
                    DestinationPath = item.DestinationPath,
                    JobType = item.JobType,
                    Success = itemSuccess,
                    ErrorMessage = itemSuccess ? null : $"Download fehlgeschlagen ({item.JobType})"
                });
            }
            else
            {
                _logger.LogError("No handler found for download type: {Type}", item.JobType);
                overallSuccess = false;
                itemResults.Add(new DownloadItemResult
                {
                    DestinationPath = item.DestinationPath,
                    JobType = item.JobType,
                    Success = false,
                    ErrorMessage = $"Kein Handler für Typ '{item.JobType}' gefunden"
                });
            }
        }

        if (overallSuccess && !cancelled)
        {
            progress.Report(100);
        }

        // The NFO describes the media that landed, so a failed *sidecar* must not suppress it:
        // previously any failure at all (a subtitle 404 being the common one) skipped NFO creation
        // entirely, leaving a perfectly good video file without its metadata for good - the retry
        // on the next run skips the already-present video via the File.Exists check above and so
        // never reached this branch again either.
        // ...but a job aborted over missing write permissions skips it: the NFO write would only
        // add a second failure for the same cause. Nothing is lost - the next run finds the video
        // through the File.Exists shortcut above, counts it as landed, and writes the NFO then.
        var mediaLanded = itemResults.Any(r => r.Success && r.JobType != DownloadType.SubtitleDownload);
        if (mediaLanded && !notWritable && job.NfoMetadata is not null && !File.Exists(job.NfoMetadata.FilePath))
        {
            _nfoService.CreateNfo(job.NfoMetadata);
        }

        // Surfaced only after the NFO step above: a job cancelled midway can still have a complete
        // video file on disk, and that file gets its metadata now or never - the next run skips it
        // via the File.Exists shortcut and never reaches this code again.
        if (cancelled)
        {
            overallSuccess = false;
            cancellationToken.ThrowIfCancellationRequested();
        }

        if (notWritable || liveStream)
        {
            overallSuccess = false;
        }

        return new DownloadJobResult
        {
            Success = overallSuccess,
            ItemResults = itemResults
        };
    }

    /// <summary>
    /// Checks whether a media item's (already validated) URL is a live stream. Only items that run
    /// through FFmpeg are checked: a live stream there is recorded without end and blocks every job
    /// queued behind it, while subtitles and .strm files are plain, short requests.
    /// </summary>
    private async Task<bool> IsLiveStreamAsync(DownloadItem item, CancellationToken cancellationToken)
    {
        if (item.JobType != DownloadType.FFmpegDownload && item.JobType != DownloadType.AudioExtraction)
        {
            return false;
        }

        return await _liveStreamDetector.IsLiveStreamAsync(item.SourceUrl, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Replaces a whole episode at once (a quality upgrade of another length): every file is written
    /// next to its destination as "*.mvdl-new", the audio tracks are checked against the new video's
    /// length, and only then is everything swapped in and the subtitles the subscription no longer
    /// wants removed. If anything fails, the staged files are deleted and the old ones stay untouched -
    /// half an episode in the new length and half in the old would be out of sync.
    /// </summary>
    private async Task<DownloadJobResult> ExecuteBundleAsync(DownloadJob job, IProgress<double> progress, CancellationToken cancellationToken)
    {
        var finalPaths = job.DownloadItems.ToDictionary(i => i, i => i.DestinationPath);
        foreach (var item in job.DownloadItems)
        {
            item.DestinationPath = finalPaths[item] + ".mvdl-new";
            item.ReplaceFilePath = null;
            DeleteIfExists(item.DestinationPath);
        }

        var swapped = false;
        try
        {
            var result = await ExecuteItemsAsync(job, progress, cancellationToken).ConfigureAwait(false);
            var failure = result.Success ? await CheckBundleLengthsAsync(job, cancellationToken).ConfigureAwait(false) : "not every file could be downloaded";
            if (failure is not null)
            {
                _logger.LogWarning("Not replacing the files of '{Title}': {Reason}. Keeping the existing files.", job.Title, failure);
                return WithFinalPaths(result, finalPaths, success: false, failure);
            }

            foreach (var item in job.DownloadItems)
            {
                FileReplacement.Replace(item.DestinationPath, finalPaths[item]);
            }

            swapped = true;
            foreach (var obsolete in job.FilesToRemove)
            {
                DeleteIfExists(obsolete);
            }

            _logger.LogInformation(
                "Replaced every file of '{Title}' with the better quality ({Count} files, {Removed} old subtitle file(s) removed).",
                job.Title,
                job.DownloadItems.Count,
                job.FilesToRemove.Count);
            return WithFinalPaths(result, finalPaths, success: true, null);
        }
        finally
        {
            foreach (var item in job.DownloadItems)
            {
                if (!swapped)
                {
                    DeleteIfExists(item.DestinationPath);
                }

                item.DestinationPath = finalPaths[item];
            }
        }
    }

    /// <summary>
    /// Checks that every staged audio track has the staged video's length, within one frame.
    /// </summary>
    /// <returns>Null when everything fits, else what does not.</returns>
    private async Task<string?> CheckBundleLengthsAsync(DownloadJob job, CancellationToken cancellationToken)
    {
        var video = job.DownloadItems.FirstOrDefault(i => i.JobType == DownloadType.FFmpegDownload);
        if (video is null)
        {
            return null;
        }

        var videoInfo = await _ffmpegService.GetMediaInfoAsync(video.DestinationPath, cancellationToken).ConfigureAwait(false);
        if (videoInfo?.Duration is not TimeSpan videoLength)
        {
            return "the length of the new video could not be read";
        }

        foreach (var track in job.DownloadItems.Where(i => i.JobType == DownloadType.AudioExtraction))
        {
            var trackInfo = await _ffmpegService.GetMediaInfoAsync(track.DestinationPath, cancellationToken).ConfigureAwait(false);
            if (trackInfo?.Duration is not TimeSpan trackLength
                || !Subscriptions.UpgradeTolerance.IsSameLength(trackLength, videoLength, videoInfo.FrameRate))
            {
                return $"the audio track '{Path.GetFileName(track.DestinationPath)}' is {trackInfo?.Duration} long, the new video {videoLength}";
            }
        }

        return null;
    }

    private static DownloadJobResult WithFinalPaths(DownloadJobResult result, Dictionary<DownloadItem, string> finalPaths, bool success, string? failure)
    {
        var stagedToFinal = finalPaths.ToDictionary(p => p.Key.DestinationPath, p => p.Value, StringComparer.Ordinal);
        var items = result.ItemResults
            .Select(r => new DownloadItemResult
            {
                DestinationPath = stagedToFinal.TryGetValue(r.DestinationPath, out var final) ? final : r.DestinationPath,
                JobType = r.JobType,
                Success = r.Success && success,
                Skipped = r.Skipped,
                ErrorMessage = r.ErrorMessage ?? (success ? null : failure)
            })
            .ToList();
        return new DownloadJobResult { Success = success, ItemResults = items };
    }

    private void DeleteIfExists(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not delete '{Path}'.", path);
        }
    }

    /// <summary>
    /// Logs a live stream as a single line and builds the item result for it. The caller aborts the
    /// rest of the job: the subtitles and metadata belong to a recording that does not exist yet.
    /// Nothing is recorded in the download history for a failed job, so the next subscription run
    /// tries again - by then the broadcast has usually aired and MediathekView lists the recording.
    /// </summary>
    private DownloadItemResult ReportLiveStream(DownloadJob job, DownloadItem item)
    {
        _logger.LogInformation(
            "'{Url}' for '{Title}' is a live stream, not a recording - skipping it for now. The next subscription run will try again; once the broadcast has aired, MediathekView usually lists the recording instead.",
            item.SourceUrl,
            job.Title);

        return new DownloadItemResult
        {
            DestinationPath = item.DestinationPath,
            JobType = item.JobType,
            Success = false,
            ErrorMessage = "Livestream statt Aufzeichnung - übersprungen, wird beim nächsten Abo-Lauf erneut versucht."
        };
    }

    /// <summary>
    /// Logs a non-writable destination as a single line and builds the item result for it.
    /// </summary>
    /// <remarks>
    /// Deliberately without a stack trace: this is a server-side filesystem problem, not a plugin
    /// fault, and the trace says nothing the message does not. The caller aborts the rest of the
    /// job right after - every remaining item writes into the same directory and would fail
    /// identically, and previously each of them produced its own logged exception. Nothing is
    /// recorded in the download history for a failed job, so the next subscription run simply tries
    /// the episode again, by which time the cause may well have been fixed.
    /// </remarks>
    /// <param name="job">The job being aborted.</param>
    /// <param name="item">The item whose destination could not be written.</param>
    /// <param name="directory">The directory that could not be written to, if known.</param>
    /// <param name="reason">What the filesystem said, carried through so a full disk is not reported as a permission problem.</param>
    /// <returns>The failed item result to report to the caller.</returns>
    private DownloadItemResult ReportNotWritable(DownloadJob job, DownloadItem item, string? directory, string reason)
    {
        var path = string.IsNullOrEmpty(directory) ? item.DestinationPath : directory;

        _logger.LogError(
            "Cannot write to '{Path}': {Reason}. Aborting the download of '{Title}' - the remaining parts of this job are skipped, and the next subscription run will try again. If this is a permission problem, check the owner and permissions of that directory for the user Jellyfin runs as.",
            path,
            reason,
            job.Title);

        return new DownloadItemResult
        {
            DestinationPath = item.DestinationPath,
            JobType = item.JobType,
            Success = false,
            ErrorMessage = $"Zielverzeichnis '{path}' ist nicht beschreibbar ({reason}). Download abgebrochen - wird beim nächsten Abo-Lauf erneut versucht."
        };
    }

    /// <summary>
    /// Validates <paramref name="item"/>'s <see cref="DownloadItem.SourceUrl"/>, falling back through
    /// <see cref="DownloadItem.FallbackSourceUrls"/> (in order) if it fails. A job can sit in the
    /// download queue - currently strictly one download at a time - for a while after its URL was
    /// already resolved and validated at discovery time; broadcaster CDN URLs are often
    /// time-limited, so the previously-valid URL can have expired by the time execution actually
    /// starts even though a lower-quality sibling from the same search result is still reachable.
    /// On success, mutates <paramref name="item"/>.SourceUrl in place to whichever URL actually
    /// validated, since every <see cref="IDownloadHandler"/> reads it directly.
    /// </summary>
    /// <param name="item">The download item to resolve a working URL for.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>True if <paramref name="item"/>.SourceUrl now points at a validated URL; false if none of it and its fallbacks validated.</returns>
    private async Task<bool> TryResolveValidUrlAsync(DownloadItem item, CancellationToken cancellationToken)
    {
        var deadUrl = item.SourceUrl;
        if (await ValidateCandidateAsync(deadUrl, cancellationToken).ConfigureAwait(false))
        {
            return true;
        }

        // Same file, same quality, other ZDF host: tried before any lower quality.
        var mirrorUrl = await TryValidateZdfMirrorAsync(deadUrl, cancellationToken).ConfigureAwait(false);
        if (mirrorUrl is not null)
        {
            _logger.LogInformation(
                "'{DeadUrl}' for '{Path}' is gone, but ZDF's other server still has the same file - using '{MirrorUrl}'.",
                deadUrl,
                item.DestinationPath,
                mirrorUrl);
            item.SourceUrl = mirrorUrl;
            return true;
        }

        if (item.FallbackSourceUrls is not { Count: > 0 })
        {
            return false;
        }

        foreach (var candidateUrl in item.FallbackSourceUrls)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(candidateUrl) || candidateUrl == deadUrl)
            {
                continue;
            }

            var fallbackUrl = await ValidateCandidateAsync(candidateUrl, cancellationToken).ConfigureAwait(false)
                ? candidateUrl
                : await TryValidateZdfMirrorAsync(candidateUrl, cancellationToken).ConfigureAwait(false);

            if (fallbackUrl is not null)
            {
                _logger.LogWarning(
                    "URL for '{Path}' expired while queued ('{DeadUrl}' - originally valid at discovery time). Falling back to '{FallbackUrl}'.",
                    item.DestinationPath,
                    deadUrl,
                    fallbackUrl);
                item.SourceUrl = fallbackUrl;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Validates <paramref name="url"/> on ZDF's other download host, if it is on one.
    /// </summary>
    /// <returns>The working URL on the other host, or <c>null</c>.</returns>
    private async Task<string?> TryValidateZdfMirrorAsync(string url, CancellationToken cancellationToken)
    {
        if (!ZdfMirrorHost.TryGetMirrorUrl(url, out var mirrorUrl) || mirrorUrl is null)
        {
            return null;
        }

        return await ValidateCandidateAsync(mirrorUrl, cancellationToken).ConfigureAwait(false) ? mirrorUrl : null;
    }

    /// <summary>
    /// Validates a single URL, treating a validation-time exception (e.g. a transient network
    /// error) the same as an outright invalid URL - just move on to the next candidate - rather
    /// than aborting the whole fallback attempt. A genuine cancellation still propagates: only
    /// non-cancellation exceptions are swallowed here.
    /// </summary>
    private async Task<bool> ValidateCandidateAsync(string url, CancellationToken cancellationToken)
    {
        try
        {
            return await _urlValidationService.ValidateUrlAsync(url, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "URL candidate validation threw for '{Url}'; treating as invalid.", url);
            return false;
        }
    }
}
