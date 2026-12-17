using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Queue;

/// <summary>
/// Manages the download queue and execution.
/// </summary>
public sealed class DownloadQueueManager : IDownloadQueueManager, IDisposable
{
    private readonly ConcurrentDictionary<Guid, ActiveDownload> _activeDownloads = new();
    private readonly Channel<ActiveDownload> _queueChannel;
    private readonly object _semaphoreLock = new();
    private readonly object _queueLock = new();
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<DownloadQueueManager> _logger;
    private readonly IConfigurationProvider _configurationProvider;
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly ConcurrentDictionary<Guid, Task> _runningDownloads = new();
    private readonly Task _queueProcessor;
    private DynamicSemaphore? _semaphore;
    private bool _disposed;

    // Set once the scan for the current batch of downloads was queued, cleared when a job is queued
    // (guarded by _queueLock).
    private bool _scanQueuedForBatch;

    /// <summary>
    /// Initializes a new instance of the <see cref="DownloadQueueManager"/> class.
    /// </summary>
    /// <param name="scopeFactory">The service scope factory.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="configurationProvider">The configuration provider.</param>
    public DownloadQueueManager(
        IServiceScopeFactory scopeFactory,
        ILogger<DownloadQueueManager> logger,
        IConfigurationProvider configurationProvider)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _configurationProvider = configurationProvider;
        Plugin.ConfigurationSaved += OnConfigurationSaved;

        _queueChannel = Channel.CreateUnbounded<ActiveDownload>();
        _queueProcessor = Task.Run(ProcessQueueAsync);
    }

    /// <summary>
    /// Gets the concurrency semaphore, creating it on first use so the configured
    /// limit is read after the plugin configuration has been applied.
    /// </summary>
    /// <returns>The dynamic concurrency semaphore.</returns>
    private DynamicSemaphore GetSemaphore()
    {
        lock (_semaphoreLock)
        {
            if (_semaphore is null)
            {
                var limit = GetParallelDownloadLimit();
                _semaphore = new DynamicSemaphore(limit);
                _logger.LogInformation(
                    "Download queue initialized with a concurrency limit of {Limit} parallel download(s).",
                    limit);
            }

            return _semaphore;
        }
    }

    /// <inheritdoc />
    public void QueueJob(DownloadJob job, Guid? subscriptionId = null)
    {
        CleanupOldDownloads();

        // Checking and adding happen under one lock: two subscription runs at the same time (the
        // scheduled task and a manual run) would otherwise both find no pending job and both queue it.
        lock (_queueLock)
        {
            // A job reaches the history only once it finished. A subscription run while it still waits
            // (a long queue takes hours) found the same item again and queued it a second time.
            var plannedPaths = PlannedPaths(job);
            var pending = _activeDownloads.Values.FirstOrDefault(d =>
                d.Status is DownloadStatus.Queued or DownloadStatus.Downloading or DownloadStatus.Processing
                && string.Equals(d.Job.ItemId, job.ItemId, StringComparison.Ordinal)
                && d.PlannedPaths.Overlaps(plannedPaths));
            if (pending is not null)
            {
                _logger.LogInformation("Not queueing '{Title}' again: it is still in the queue (ID: {Id}).", job.Title, pending.Id);
                return;
            }

            var activeDownload = new ActiveDownload
            {
                Job = job,
                Status = DownloadStatus.Queued,
                SubscriptionId = subscriptionId,
                PlannedPaths = plannedPaths,
                // Linked to shutdown so Dispose() actually stops an in-progress download instead of
                // letting it run on against a disposed service scope.
                Cts = CancellationTokenSource.CreateLinkedTokenSource(_shutdownCts.Token)
            };

            if (_activeDownloads.TryAdd(activeDownload.Id, activeDownload))
            {
                _scanQueuedForBatch = false;
                if (_queueChannel.Writer.TryWrite(activeDownload))
                {
                    _logger.LogInformation("Queued download job '{Title}' (ID: {Id}).", job.Title, activeDownload.Id);
                }
                else
                {
                    _logger.LogError("Failed to write download job '{Title}' (ID: {Id}) to channel.", job.Title, activeDownload.Id);
                    activeDownload.Status = DownloadStatus.Failed;
                    activeDownload.ErrorMessage = "Internal error: Queue full or closed.";
                }
            }
        }
    }

    /// <summary>
    /// The files a job writes (or replaces). Two jobs for the same item write the same files; jobs
    /// for the same item with other files (e.g. another audio track) are no duplicates.
    /// </summary>
    /// <param name="job">The job.</param>
    /// <returns>The paths.</returns>
    internal static HashSet<string> PlannedPaths(DownloadJob job) =>
        job.DownloadItems
            .SelectMany(i => new[] { i.DestinationPath, i.ReplaceFilePath })
            .OfType<string>()
            .Where(p => p.Length > 0)
            .ToHashSet(StringComparer.Ordinal);

    private void CleanupOldDownloads()
    {
        // Remove downloads that are finished/failed/cancelled and older than 24 hours
        var cutoff = DateTimeOffset.UtcNow.AddHours(-24);
        var keysToRemove = _activeDownloads
            .Where(kvp => (kvp.Value.Status == DownloadStatus.Finished ||
                           kvp.Value.Status == DownloadStatus.Failed ||
                           kvp.Value.Status == DownloadStatus.Cancelled) &&
                          kvp.Value.CreatedAt < cutoff)
            .Select(kvp => kvp.Key)
            .ToList();

        foreach (var key in keysToRemove)
        {
            if (_activeDownloads.TryRemove(key, out var removed))
            {
                removed.Cts.Dispose();
            }
        }
    }

    /// <inheritdoc />
    public void CancelJob(Guid id)
    {
        if (_activeDownloads.TryGetValue(id, out var download))
        {
            if (download.Status == DownloadStatus.Finished || download.Status == DownloadStatus.Failed || download.Status == DownloadStatus.Cancelled)
            {
                throw new InvalidOperationException($"Cannot cancel a download that is already in state '{download.Status}'.");
            }

            download.Cts.Cancel();
            download.Status = DownloadStatus.Cancelled;
            _logger.LogInformation("Cancelled download job '{Title}' (ID: {Id}).", download.Job.Title, id);
        }
        else
        {
            throw new KeyNotFoundException($"Download job with ID '{id}' not found.");
        }
    }

    /// <inheritdoc />
    public void CancelAllJobs()
    {
        _logger.LogInformation("Cancellation of all download jobs requested.");
        foreach (var download in _activeDownloads.Values)
        {
            if (download.Status == DownloadStatus.Queued ||
                download.Status == DownloadStatus.Downloading ||
                download.Status == DownloadStatus.Processing)
            {
                try
                {
                    download.Cts.Cancel();
                    download.Status = DownloadStatus.Cancelled;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error cancelling job '{Title}' (ID: {Id}).", download.Job.Title, download.Id);
                }
            }
        }
    }

    /// <inheritdoc />
    public void ClearInactiveJobs()
    {
        _logger.LogInformation("Clearing all inactive download jobs from list.");
        var keysToRemove = _activeDownloads
            .Where(kvp => kvp.Value.Status == DownloadStatus.Finished ||
                           kvp.Value.Status == DownloadStatus.Failed ||
                           kvp.Value.Status == DownloadStatus.Cancelled)
            .Select(kvp => kvp.Key)
            .ToList();

        foreach (var key in keysToRemove)
        {
            if (_activeDownloads.TryRemove(key, out var removed))
            {
                removed.Cts.Dispose();
            }
        }
    }

    /// <inheritdoc />
    public IEnumerable<ActiveDownload> GetActiveDownloads()
    {
        return _activeDownloads.Values.OrderByDescending(d => d.CreatedAt);
    }

    /// <summary>
    /// Disposes the manager, cancelling the queue loop and any download still running and waiting
    /// (bounded) for them to unwind before the primitives they use are torn down.
    /// </summary>
    /// <remarks>
    /// The wait matters: a download can easily run for minutes, and disposing <c>_shutdownCts</c>
    /// while it is still running leaves it working against torn-down primitives on a
    /// fire-and-forget task where nothing observes the failure. Cancelling first also actually
    /// stops those downloads, because their token sources are linked to <c>_shutdownCts</c>.
    /// </remarks>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Plugin.ConfigurationSaved -= OnConfigurationSaved;

        try
        {
            _shutdownCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already torn down - nothing left to signal.
        }

        // Give the queue loop and any in-flight download a bounded chance to observe the
        // cancellation and run their cleanup before the primitives disappear underneath them.
        try
        {
            var pending = _runningDownloads.Values.Append(_queueProcessor).ToArray();
            _ = Task.WaitAll(pending, TimeSpan.FromSeconds(15));
        }
        catch (AggregateException)
        {
            // WaitAll surfaces the cancellations we just triggered - the expected outcome here.
        }
        catch (ObjectDisposedException)
        {
            // A task's underlying state was already torn down; nothing left to wait for.
        }

        foreach (var download in _activeDownloads.Values)
        {
            download.Cts.Dispose();
        }

        _activeDownloads.Clear();
        _runningDownloads.Clear();
        _shutdownCts.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Gets the limit of simultaneous downloads from the plugin configuration, clamped to the range 1..10.
    /// </summary>
    /// <returns>The configured download concurrency limit.</returns>
    private int GetParallelDownloadLimit()
    {
        const int AbsoluteMaximum = 10;

        var configured = _configurationProvider.ConfigurationOrNull?.Download.MaxParallelDownloads ?? 1;
        var limit = Math.Clamp(configured, 1, AbsoluteMaximum);

        if (limit != configured)
        {
            _logger.LogWarning(
                "Configured MaxParallelDownloads value {Configured} is outside the supported range 1..{Maximum}. Using {Limit} instead.",
                configured,
                AbsoluteMaximum,
                limit);
        }

        return limit;
    }

    /// <summary>
    /// Handles plugin configuration updates by adjusting the concurrency limit without a restart.
    /// </summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="eventArgs">The event arguments.</param>
    private void OnConfigurationSaved(object? sender, EventArgs eventArgs)
    {
        try
        {
            var newLimit = GetParallelDownloadLimit();
            lock (_semaphoreLock)
            {
                if (_semaphore is null)
                {
                    // The semaphore is created lazily on first use and will pick up the
                    // current configuration at that point.
                    return;
                }

                var oldLimit = _semaphore.CurrentLimit;
                if (oldLimit == newLimit)
                {
                    return;
                }

                _semaphore.SetLimit(newLimit);
                _logger.LogInformation(
                    "Adjusted the parallel download limit to {NewLimit} (previous limit: {OldLimit}).",
                    newLimit,
                    oldLimit);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to apply the updated download concurrency limit.");
        }
    }

    private async Task ProcessQueueAsync()
    {
        try
        {
            while (await _queueChannel.Reader.WaitToReadAsync(_shutdownCts.Token).ConfigureAwait(false))
            {
                while (_queueChannel.Reader.TryRead(out var download))
                {
                    if (download.Status == DownloadStatus.Cancelled)
                    {
                        continue;
                    }

                    await GetSemaphore().WaitAsync(_shutdownCts.Token).ConfigureAwait(false);

                    if (download.Status == DownloadStatus.Cancelled)
                    {
                        GetSemaphore().Release();
                        continue;
                    }

                    var downloadId = download.Id;
                    var runningTask = Task.Run(
                        async () =>
                        {
                            try
                            {
                                await ExecuteDownloadAsync(download).ConfigureAwait(false);
                            }
                            catch (OperationCanceledException)
                            {
                                _logger.LogInformation("Download job '{Title}' (ID: {Id}) was cancelled.", download.Job.Title, download.Id);
                            }
                            catch (Exception ex)
                            {
                                _logger.LogError(ex, "Error executing download job '{Title}' (ID: {Id}).", download.Job.Title, download.Id);
                            }
                            finally
                            {
                                _runningDownloads.TryRemove(downloadId, out _);
                                GetSemaphore().Release();
                            }
                        },
                        _shutdownCts.Token);

                    // A short download can reach its finally - and its TryRemove - before this
                    // line runs, which would strand the finished task in the dictionary forever.
                    // Pruning completed entries on every insert makes that race self-healing;
                    // with at most ten parallel downloads there is only a handful to look at.
                    foreach (var finished in _runningDownloads.Where(kvp => kvp.Value.IsCompleted).ToList())
                    {
                        _runningDownloads.TryRemove(finished.Key, out _);
                    }

                    _runningDownloads[downloadId] = runningTask;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Ignore
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in download queue loop.");
        }
    }

    private async Task ExecuteDownloadAsync(ActiveDownload download)
    {
        download.Status = DownloadStatus.Downloading;

        _logger.LogInformation("Starting execution of download job '{Title}' (ID: {Id}).", download.Job.Title, download.Id);

        using var scope = _scopeFactory.CreateScope();
        var downloadManager = scope.ServiceProvider.GetRequiredService<IDownloadManager>();
        var historyRepository = scope.ServiceProvider.GetRequiredService<IDownloadHistoryRepository>();
        var libraryManager = scope.ServiceProvider.GetRequiredService<ILibraryManager>();
        var audioLanguageBackfill = scope.ServiceProvider.GetRequiredService<IUndefinedAudioLanguageBackfill>();

        var progress = new Progress<double>(p =>
        {
            download.Progress = p;
            if (p > 90 && download.Status == DownloadStatus.Downloading)
            {
                download.Status = DownloadStatus.Processing;
            }
        });

        try
        {
            var result = await downloadManager.ExecuteJobAsync(download.Job, progress, download.Cts.Token).ConfigureAwait(false);

            if (result.Success)
            {
                download.Status = DownloadStatus.Finished;
                download.Progress = 100;
                download.ItemResults = result.ItemResults;

                // Save every item in the job to history. Items grouped in from their own distinct
                // search result (see AudioVariantGroupingService) carry their own SourceItemId so
                // *that* result is recorded too - otherwise it would keep reappearing as a fresh,
                // ungrouped item on every future subscription run.
                foreach (var item in download.Job.DownloadItems)
                {
                    // A track check's job title carries its marker for the download list; the history keeps the plain title.
                    await historyRepository.AddAsync(
                        item.SourceUrl,
                        item.SourceItemId ?? download.Job.ItemId,
                        download.SubscriptionId ?? Guid.Empty,
                        item.DestinationPath,
                        item.JobType == DownloadType.AudioResync ? download.Job.ItemInfo.Title : download.Job.Title,
                        download.Job.ItemInfo.Language).ConfigureAwait(false);
                }

                await BackfillUndefinedAudioLanguagesAsync(audioLanguageBackfill, download).ConfigureAwait(false);

                // Only trigger a scan when no downloads are queued or still running.
                if (_configurationProvider.ConfigurationOrNull?.Download.ScanLibraryAfterDownload == true
                    && ClaimScanForBatch())
                {
                    _logger.LogInformation("Triggering library scan (all downloads finished).");
                    libraryManager.QueueLibraryScan();
                }
            }
            else if (download.Status != DownloadStatus.Cancelled)
            {
                download.Status = DownloadStatus.Failed;
                download.ErrorMessage = "Download fehlgeschlagen (Details siehe unten).";
                download.ItemResults = result.ItemResults;
            }
        }
        catch (OperationCanceledException)
        {
            download.Status = DownloadStatus.Cancelled;
        }
        catch (Exception ex)
        {
            download.Status = DownloadStatus.Failed;
            download.ErrorMessage = ex.Message;
            _logger.LogError(ex, "Exception during download job '{Title}' (ID: {Id}).", download.Job.Title, download.Id);
        }
    }

    /// <summary>
    /// Tells whether the queue has drained and this job is the one to queue the library scan. The
    /// status of a job turns "finished" before its history is written: two jobs ending close together
    /// both saw the queue drained afterwards and queued a scan each.
    /// </summary>
    /// <returns>True for exactly one job per drained batch.</returns>
    private bool ClaimScanForBatch()
    {
        lock (_queueLock)
        {
            var drained = _activeDownloads.Values.All(d => d.Status != DownloadStatus.Queued
                && d.Status != DownloadStatus.Downloading
                && d.Status != DownloadStatus.Processing);
            if (!drained || _scanQueuedForBatch)
            {
                return false;
            }

            _scanQueuedForBatch = true;
            return true;
        }
    }

    /// <summary>
    /// After a job landed, fills in the language of any "*.und.mka" sitting in the same folder, now
    /// that an original language is configured. Covers the manual downloads that never pass through
    /// a subscription run; only the folder the files landed in is looked at, never the whole library.
    /// </summary>
    private async Task BackfillUndefinedAudioLanguagesAsync(IUndefinedAudioLanguageBackfill backfill, ActiveDownload download)
    {
        var config = _configurationProvider.ConfigurationOrNull;
        if (config == null)
        {
            return;
        }

        var subscription = download.SubscriptionId is { } subscriptionId
            ? config.Subscriptions.FirstOrDefault(s => s.Id == subscriptionId)
            : null;

        var language = !string.IsNullOrWhiteSpace(subscription?.Metadata.OriginalLanguage)
            ? subscription!.Metadata.OriginalLanguage
            : config.SubscriptionDefaults.MetadataSettings.OriginalLanguage;

        var directory = Path.GetDirectoryName(download.Job.DownloadItems.FirstOrDefault()?.DestinationPath);

        try
        {
            await backfill.BackfillAsync(directory, language, recursive: false, sourceOfFile: null, download.Cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Shutting down mid-job: the next run picks the files up again.
        }
    }
}
