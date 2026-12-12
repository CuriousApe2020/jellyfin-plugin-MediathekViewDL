using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Handlers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class DownloadManagerTests
{
    private readonly Mock<ILogger<DownloadManager>> _loggerMock;
    private readonly Mock<INfoService> _nfoServiceMock;
    private readonly Mock<IFileDownloader> _fileDownloaderMock;
    private readonly Mock<IUrlValidationService> _validationServiceMock;
    private readonly Mock<IHlsLiveStreamDetector> _liveStreamDetectorMock;
    private readonly Mock<IThumbnailService> _thumbnailServiceMock;
    private readonly DownloadManager _downloadManager;

    public DownloadManagerTests()
    {
        _loggerMock = new Mock<ILogger<DownloadManager>>();
        _nfoServiceMock = new Mock<INfoService>();
        _fileDownloaderMock = new Mock<IFileDownloader>();
        _validationServiceMock = new Mock<IUrlValidationService>();
        _liveStreamDetectorMock = new Mock<IHlsLiveStreamDetector>();
        _thumbnailServiceMock = new Mock<IThumbnailService>();

        var handler = _fileDownloaderMock.As<IDownloadHandler>();
        handler.Setup(h => h.CanHandle(It.IsAny<DownloadType>())).Returns(true);
        handler.Setup(h => h.ExecuteAsync(
                It.IsAny<DownloadItem>(),
                It.IsAny<DownloadJob>(),
                It.IsAny<IProgress<double>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        _downloadManager = new DownloadManager(
            _loggerMock.Object,
            _nfoServiceMock.Object,
            new[] { handler.Object },
            _validationServiceMock.Object,
            _liveStreamDetectorMock.Object,
            _thumbnailServiceMock.Object);
    }

    private static DownloadJob CreateJob(string sourceUrl, string destPath, DownloadType type = DownloadType.SubtitleDownload, IReadOnlyList<string>? fallbackSourceUrls = null)
    {
        return new DownloadJob
        {
            ItemId = "test-item",
            ItemInfo = new VideoInfo { Title = "Test Video" },
            Title = "Test Video",
            DownloadItems =
            {
                new DownloadItem
                {
                    SourceUrl = sourceUrl,
                    FallbackSourceUrls = fallbackSourceUrls,
                    DestinationPath = destPath,
                    JobType = type
                }
            }
        };
    }

    [Fact]
    public async Task ExecuteJobAsync_ShouldStopAndNotLogAnError_WhenValidationIsCancelled()
    {
        // Arrange: reproduces a real server log - the user hit "cancel all downloads" while a job
        // was mid-flight, the cancellation surfaced out of URL validation as a TaskCanceledException,
        // and the general catch treated it as a failed URL: an [ERR] for a user action, and the job
        // ground on through its remaining items.
        var videoPath = Path.Combine(Path.GetTempPath(), $"video_{Guid.NewGuid():N}.mp4");
        var subtitlePath = Path.Combine(Path.GetTempPath(), $"subs_{Guid.NewGuid():N}.ttml");

        var job = CreateJob("https://zdf.de/video.mp4", videoPath, DownloadType.FFmpegDownload);
        job.DownloadItems.Add(new DownloadItem
        {
            SourceUrl = "https://zdf.de/subs.ttml",
            DestinationPath = subtitlePath,
            JobType = DownloadType.SubtitleDownload
        });

        using var cts = new CancellationTokenSource();

        // Cancel *during* validation, exactly as the real cancellation arrived - pre-cancelling
        // would just trip the loop's top-of-iteration check and never reach the code under test.
        _validationServiceMock
            .Setup(s => s.ValidateUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback(() => cts.Cancel())
            .ThrowsAsync(new TaskCanceledException("A task was canceled."));

        // Act / Assert: the cancellation must surface as such, not be reported as a URL failure.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), cts.Token));

        _fileDownloaderMock.As<IDownloadHandler>().Verify(
            h => h.ExecuteAsync(It.IsAny<DownloadItem>(), It.IsAny<DownloadJob>(),
                It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()),
            Times.Never());
    }

    [Fact]
    public async Task ExecuteJobAsync_ShouldNotProcessRemainingItems_WhenAHandlerIsCancelled()
    {
        // Arrange: the video handler is cancelled partway; the subtitle item behind it must not
        // then be picked up and validated as if nothing had happened.
        var videoPath = Path.Combine(Path.GetTempPath(), $"video_{Guid.NewGuid():N}.mp4");
        var subtitlePath = Path.Combine(Path.GetTempPath(), $"subs_{Guid.NewGuid():N}.ttml");

        var job = CreateJob("https://zdf.de/video.mp4", videoPath, DownloadType.FFmpegDownload);
        job.DownloadItems.Add(new DownloadItem
        {
            SourceUrl = "https://zdf.de/subs.ttml",
            DestinationPath = subtitlePath,
            JobType = DownloadType.SubtitleDownload
        });

        _validationServiceMock
            .Setup(s => s.ValidateUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        using var cts = new CancellationTokenSource();

        _fileDownloaderMock.As<IDownloadHandler>()
            .Setup(h => h.ExecuteAsync(
                It.IsAny<DownloadItem>(),
                It.IsAny<DownloadJob>(),
                It.IsAny<IProgress<double>>(),
                It.IsAny<CancellationToken>()))
            .Callback(() => cts.Cancel())
            .ThrowsAsync(new OperationCanceledException());

        // Act / Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), cts.Token));

        // Exactly one item was reached; the one behind it must not have been validated.
        _validationServiceMock.Verify(
            s => s.ValidateUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Once());
    }

    [Fact]
    public async Task ExecuteJobAsync_ShouldStillWriteNfo_WhenOnlyASubtitleSidecarFailed()
    {
        // Arrange: a video item that succeeds plus a subtitle item that fails.
        var videoPath = Path.Combine(Path.GetTempPath(), $"video_{Guid.NewGuid():N}.mp4");
        var subtitlePath = Path.Combine(Path.GetTempPath(), $"subs_{Guid.NewGuid():N}.ttml");
        var nfoPath = Path.Combine(Path.GetTempPath(), $"nfo_{Guid.NewGuid():N}.nfo");

        var job = CreateJob("https://ard.de/video.mp4", videoPath, DownloadType.FFmpegDownload);
        job.DownloadItems.Add(new DownloadItem
        {
            SourceUrl = "https://ard.de/subs.ttml",
            DestinationPath = subtitlePath,
            JobType = DownloadType.SubtitleDownload
        });
        job.NfoMetadata = new NfoDTO { FilePath = nfoPath };

        _validationServiceMock
            .Setup(s => s.ValidateUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var handler = _fileDownloaderMock.As<IDownloadHandler>();
        handler.Setup(h => h.ExecuteAsync(
                It.Is<DownloadItem>(i => i.JobType == DownloadType.SubtitleDownload),
                It.IsAny<DownloadJob>(),
                It.IsAny<IProgress<double>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        // Act
        var result = await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert: the job as a whole failed, but the video landed - so its NFO must still be written.
        Assert.False(result.Success);
        _nfoServiceMock.Verify(n => n.CreateNfo(It.IsAny<NfoDTO>()), Times.Once());
    }

    [Fact]
    public async Task ExecuteJobAsync_ShouldSaveThumbnail_WhenTheVideoLanded()
    {
        // Arrange
        var videoPath = Path.Combine(Path.GetTempPath(), $"video_{Guid.NewGuid():N}.mp4");
        var job = CreateJob("https://zdf.de/video.mp4", videoPath, DownloadType.FFmpegDownload);
        job.Thumbnail = new ThumbnailRequest("https://www.zdf.de/video/folge-1", videoPath);
        _validationServiceMock
            .Setup(s => s.ValidateUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        _thumbnailServiceMock.Verify(t => t.SaveThumbnailAsync(job.Thumbnail, It.IsAny<CancellationToken>()), Times.Once());
    }

    [Fact]
    public async Task ExecuteJobAsync_ShouldSaveThumbnailBeforeWritingNfo()
    {
        // Arrange: the NFO must be the last file a job writes.
        var videoPath = Path.Combine(Path.GetTempPath(), $"video_{Guid.NewGuid():N}.mp4");
        var nfoPath = Path.Combine(Path.GetTempPath(), $"nfo_{Guid.NewGuid():N}.nfo");
        var job = CreateJob("https://zdf.de/video.mp4", videoPath, DownloadType.FFmpegDownload);
        job.Thumbnail = new ThumbnailRequest("https://www.zdf.de/video/folge-1", videoPath);
        job.NfoMetadata = new NfoDTO { FilePath = nfoPath };
        var calls = new List<string>();
        _validationServiceMock
            .Setup(s => s.ValidateUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _thumbnailServiceMock
            .Setup(t => t.SaveThumbnailAsync(job.Thumbnail, It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("thumb"))
            .ReturnsAsync(true);
        _nfoServiceMock
            .Setup(n => n.CreateNfo(job.NfoMetadata))
            .Callback(() => calls.Add("nfo"));

        // Act
        await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.Equal(new[] { "thumb", "nfo" }, calls);
    }

    [Fact]
    public async Task ExecuteJobAsync_ShouldStillWriteNfo_WhenCancelledDuringThumbnail()
    {
        // Arrange: the run is cancelled while the preview image is being fetched.
        var videoPath = Path.Combine(Path.GetTempPath(), $"video_{Guid.NewGuid():N}.mp4");
        var nfoPath = Path.Combine(Path.GetTempPath(), $"nfo_{Guid.NewGuid():N}.nfo");
        var job = CreateJob("https://zdf.de/video.mp4", videoPath, DownloadType.FFmpegDownload);
        job.Thumbnail = new ThumbnailRequest("https://www.zdf.de/video/folge-1", videoPath);
        job.NfoMetadata = new NfoDTO { FilePath = nfoPath };
        using var cts = new CancellationTokenSource();
        _validationServiceMock
            .Setup(s => s.ValidateUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _thumbnailServiceMock
            .Setup(t => t.SaveThumbnailAsync(job.Thumbnail, It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                await cts.CancelAsync();
                throw new OperationCanceledException(cts.Token);
            });

        // Act
        var exception = await Record.ExceptionAsync(() => _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), cts.Token));

        // Assert: the NFO is written before the cancellation is surfaced.
        Assert.IsAssignableFrom<OperationCanceledException>(exception);
        _nfoServiceMock.Verify(n => n.CreateNfo(job.NfoMetadata), Times.Once());
    }

    [Fact]
    public async Task ExecuteJobAsync_ShouldNameThePreviewImageInTheNfo()
    {
        // Arrange: the image next to the video (stored by the thumbnail step or there already).
        var directory = Path.Combine(Path.GetTempPath(), $"nfothumb_{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var videoPath = Path.Combine(directory, "S2026E229 - Folge.mkv");
        var nfoPath = Path.Combine(directory, "S2026E229 - Folge.nfo");
        var thumbPath = Path.Combine(directory, "S2026E229 - Folge-thumb.jpg");
        await File.WriteAllTextAsync(thumbPath, "JPEG");
        var job = CreateJob("https://zdf.de/video.mp4", videoPath, DownloadType.FFmpegDownload);
        job.NfoMetadata = new NfoDTO { FilePath = nfoPath };
        _validationServiceMock
            .Setup(s => s.ValidateUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        try
        {
            // Act
            await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), CancellationToken.None);

            // Assert
            _nfoServiceMock.Verify(n => n.CreateNfo(It.Is<NfoDTO>(d => d.ThumbnailPath == thumbPath)), Times.Once());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteJobAsync_ShouldNotSaveThumbnail_WhenTheVideoFailed()
    {
        // Arrange
        var videoPath = Path.Combine(Path.GetTempPath(), $"video_{Guid.NewGuid():N}.mp4");
        var job = CreateJob("https://zdf.de/video.mp4", videoPath, DownloadType.FFmpegDownload);
        job.Thumbnail = new ThumbnailRequest("https://www.zdf.de/video/folge-1", videoPath);
        _validationServiceMock
            .Setup(s => s.ValidateUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _fileDownloaderMock.As<IDownloadHandler>()
            .Setup(h => h.ExecuteAsync(It.IsAny<DownloadItem>(), It.IsAny<DownloadJob>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        // Act
        await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        _thumbnailServiceMock.Verify(t => t.SaveThumbnailAsync(It.IsAny<ThumbnailRequest>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Fact]
    public async Task ExecuteJobAsync_ShouldNotWriteNfo_WhenTheMediaItemItselfFailed()
    {
        // Arrange
        var videoPath = Path.Combine(Path.GetTempPath(), $"video_{Guid.NewGuid():N}.mp4");
        var nfoPath = Path.Combine(Path.GetTempPath(), $"nfo_{Guid.NewGuid():N}.nfo");

        var job = CreateJob("https://ard.de/video.mp4", videoPath, DownloadType.FFmpegDownload);
        job.NfoMetadata = new NfoDTO { FilePath = nfoPath };

        _validationServiceMock
            .Setup(s => s.ValidateUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        _fileDownloaderMock.As<IDownloadHandler>()
            .Setup(h => h.ExecuteAsync(
                It.IsAny<DownloadItem>(),
                It.IsAny<DownloadJob>(),
                It.IsAny<IProgress<double>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        // Act
        var result = await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert: no media landed, so there is nothing for an NFO to describe.
        Assert.False(result.Success);
        _nfoServiceMock.Verify(n => n.CreateNfo(It.IsAny<NfoDTO>()), Times.Never());
    }

    [Fact]
    public async Task ExecuteJobAsync_ShouldAbortTheWholeJob_WhenWritingIsNotPermitted()
    {
        // Arrange: reproduces a real server log - the library directory was not writable for the
        // user Jellyfin runs as, and every single item of every single episode ran into it in turn,
        // each logging its own stack trace. The video item fails here; the subtitle behind it
        // targets the same directory and cannot possibly fare better.
        var videoPath = Path.Combine(Path.GetTempPath(), $"video_{Guid.NewGuid():N}.mp4");
        var subtitlePath = Path.Combine(Path.GetTempPath(), $"subs_{Guid.NewGuid():N}.ttml");
        var nfoPath = Path.Combine(Path.GetTempPath(), $"nfo_{Guid.NewGuid():N}.nfo");

        var job = CreateJob("https://ard.de/video.mp4", videoPath, DownloadType.FFmpegDownload);
        job.DownloadItems.Add(new DownloadItem
        {
            SourceUrl = "https://ard.de/subs.ttml",
            DestinationPath = subtitlePath,
            JobType = DownloadType.SubtitleDownload
        });
        job.NfoMetadata = new NfoDTO { FilePath = nfoPath };

        _validationServiceMock
            .Setup(s => s.ValidateUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var deniedMessage = $"Access to the path '{videoPath}' is denied.";
        _fileDownloaderMock.As<IDownloadHandler>()
            .Setup(h => h.ExecuteAsync(
                It.Is<DownloadItem>(i => i.JobType == DownloadType.FFmpegDownload),
                It.IsAny<DownloadJob>(),
                It.IsAny<IProgress<double>>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new UnauthorizedAccessException(deniedMessage));

        // Act
        var result = await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert: the attempt is abandoned outright rather than ground through item by item.
        Assert.False(result.Success);

        _fileDownloaderMock.As<IDownloadHandler>().Verify(
            h => h.ExecuteAsync(
                It.Is<DownloadItem>(i => i.JobType == DownloadType.SubtitleDownload),
                It.IsAny<DownloadJob>(),
                It.IsAny<IProgress<double>>(),
                It.IsAny<CancellationToken>()),
            Times.Never());

        // The NFO would only be a second failure for the same cause.
        _nfoServiceMock.Verify(n => n.CreateNfo(It.IsAny<NfoDTO>()), Times.Never());

        // And the reason has to reach the UI - "Download fehlgeschlagen" would send the user
        // looking at the broadcaster instead of at their own file permissions.
        var failure = Assert.Single(result.ItemResults);
        Assert.False(failure.Success);
        Assert.NotNull(failure.ErrorMessage);
        Assert.Contains("nicht beschreibbar", failure.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains(deniedMessage, failure.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteJobAsync_ShouldKeepProcessingRemainingItems_WhenAnItemFailsForAnyOtherReason()
    {
        // Arrange: the counterpart to the test above - only a non-writable destination aborts the
        // job. An ordinary failure on the video (a dead CDN URL, say) must still leave the
        // subtitle its own attempt, exactly as before.
        var videoPath = Path.Combine(Path.GetTempPath(), $"video_{Guid.NewGuid():N}.mp4");
        var subtitlePath = Path.Combine(Path.GetTempPath(), $"subs_{Guid.NewGuid():N}.ttml");

        var job = CreateJob("https://ard.de/video.mp4", videoPath, DownloadType.FFmpegDownload);
        job.DownloadItems.Add(new DownloadItem
        {
            SourceUrl = "https://ard.de/subs.ttml",
            DestinationPath = subtitlePath,
            JobType = DownloadType.SubtitleDownload
        });

        _validationServiceMock
            .Setup(s => s.ValidateUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        _fileDownloaderMock.As<IDownloadHandler>()
            .Setup(h => h.ExecuteAsync(
                It.Is<DownloadItem>(i => i.JobType == DownloadType.FFmpegDownload),
                It.IsAny<DownloadJob>(),
                It.IsAny<IProgress<double>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        // Act
        var result = await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.False(result.Success);
        Assert.Equal(2, result.ItemResults.Count);
    }

    [Fact]
    public async Task ExecuteJobAsync_ValidationReturnsFalse_SkipsHandlerAndReturnsFalse()
    {
        // Arrange
        var destPath = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.tmp");
        var job = CreateJob("https://ard.de/deleted.mp4", destPath);

        _validationServiceMock
            .Setup(s => s.ValidateUrlAsync("https://ard.de/deleted.mp4", It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        // Act
        var result = await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.False(result.Success);
        _fileDownloaderMock.As<IDownloadHandler>().Verify(
            h => h.ExecuteAsync(It.IsAny<DownloadItem>(), It.IsAny<DownloadJob>(),
                It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()),
            Times.Never());
    }

    [Fact]
    public async Task ExecuteJobAsync_ValidationThrowsException_SkipsHandlerAndReturnsFalse()
    {
        // Arrange
        var destPath = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.tmp");
        var job = CreateJob("https://ard.de/video.mp4", destPath);

        _validationServiceMock
            .Setup(s => s.ValidateUrlAsync("https://ard.de/video.mp4", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Server returned 404"));

        // Act
        var result = await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.False(result.Success);
        _fileDownloaderMock.As<IDownloadHandler>().Verify(
            h => h.ExecuteAsync(It.IsAny<DownloadItem>(), It.IsAny<DownloadJob>(),
                It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()),
            Times.Never());
    }

    [Fact]
    public async Task ExecuteJobAsync_ValidationSucceeds_ExecutesHandler()
    {
        // Arrange
        var destPath = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.tmp");
        var job = CreateJob("https://ard.de/video.mp4", destPath);

        _validationServiceMock
            .Setup(s => s.ValidateUrlAsync("https://ard.de/video.mp4", It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        var result = await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.True(result.Success);
        _fileDownloaderMock.As<IDownloadHandler>().Verify(
            h => h.ExecuteAsync(
                It.Is<DownloadItem>(i => i.SourceUrl == "https://ard.de/video.mp4"),
                job,
                It.IsAny<IProgress<double>>(),
                It.IsAny<CancellationToken>()),
            Times.Once());
    }

    [Fact]
    public async Task ExecuteJobAsync_PrimaryUrlExpiredWhileQueued_FallsBackToStillValidFallback()
    {
        // Arrange: simulates a URL that validated fine at discovery time but has since expired
        // while the job sat in the (currently strictly-serial) download queue - a lower-quality
        // sibling from the same search result is still reachable.
        var destPath = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.tmp");
        var job = CreateJob(
            "https://ard.de/expired-hd.mp4",
            destPath,
            fallbackSourceUrls: new[] { "https://ard.de/still-valid-sd.mp4" });

        _validationServiceMock
            .Setup(s => s.ValidateUrlAsync("https://ard.de/expired-hd.mp4", It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        _validationServiceMock
            .Setup(s => s.ValidateUrlAsync("https://ard.de/still-valid-sd.mp4", It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        var result = await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.True(result.Success);
        _fileDownloaderMock.As<IDownloadHandler>().Verify(
            h => h.ExecuteAsync(
                It.Is<DownloadItem>(i => i.SourceUrl == "https://ard.de/still-valid-sd.mp4"),
                job,
                It.IsAny<IProgress<double>>(),
                It.IsAny<CancellationToken>()),
            Times.Once());
    }

    [Fact]
    public async Task ExecuteJobAsync_PrimaryAndAllFallbackUrlsInvalid_SkipsHandlerAndReturnsFalse()
    {
        // Arrange
        var destPath = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.tmp");
        var job = CreateJob(
            "https://ard.de/expired-hd.mp4",
            destPath,
            fallbackSourceUrls: new[] { "https://ard.de/also-expired-sd.mp4" });

        _validationServiceMock
            .Setup(s => s.ValidateUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        // Act
        var result = await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.False(result.Success);
        _fileDownloaderMock.As<IDownloadHandler>().Verify(
            h => h.ExecuteAsync(It.IsAny<DownloadItem>(), It.IsAny<DownloadJob>(),
                It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()),
            Times.Never());
    }

    [Fact]
    public async Task ExecuteJobAsync_FileAlreadyExists_SkipsDownload()
    {
        // Arrange
        var destPath = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.tmp");
        File.WriteAllText(destPath, "existing content");
        try
        {
            var job = CreateJob("https://ard.de/video.mp4", destPath);

            _validationServiceMock
                .Setup(s => s.ValidateUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);

            // Act
            var result = await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), CancellationToken.None);

            // Assert
            Assert.True(result.Success);
            _fileDownloaderMock.As<IDownloadHandler>().Verify(
                h => h.ExecuteAsync(It.IsAny<DownloadItem>(), It.IsAny<DownloadJob>(),
                    It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()),
                Times.Never());
        }
        finally
        {
            File.Delete(destPath);
        }
    }

    [Fact]
    public async Task ExecuteJobAsync_ShouldUseTheOtherZdfHost_WhenTheFileIsGoneFromOneHost()
    {
        // Arrange: reproduces a real server log - the HD file had vanished from "nrodlzdf" while
        // "rodlzdf" still served it under the same path, and the job fell back to 808k instead.
        var destPath = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.tmp");
        const string GoneHd = "https://nrodlzdf-a.akamaihd.net/de/zdf/26/12/film/1/film_a1a2_6660k_p37v17.mp4";
        const string MirrorHd = "https://rodlzdf-a.akamaihd.net/de/zdf/26/12/film/1/film_a1a2_6660k_p37v17.mp4";
        const string Low = "https://rodlzdf-a.akamaihd.net/de/zdf/26/12/film/1/film_a1a2_808k_p11v17.mp4";
        var job = CreateJob(GoneHd, destPath, DownloadType.FFmpegDownload, new[] { Low });

        _validationServiceMock
            .Setup(s => s.ValidateUrlAsync(GoneHd, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        _validationServiceMock
            .Setup(s => s.ValidateUrlAsync(MirrorHd, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _validationServiceMock
            .Setup(s => s.ValidateUrlAsync(Low, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        var result = await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.True(result.Success);
        _fileDownloaderMock.As<IDownloadHandler>().Verify(
            h => h.ExecuteAsync(
                It.Is<DownloadItem>(i => i.SourceUrl == MirrorHd),
                job,
                It.IsAny<IProgress<double>>(),
                It.IsAny<CancellationToken>()),
            Times.Once());
    }

    [Fact]
    public async Task ExecuteJobAsync_ShouldTryTheOtherZdfHostOfAFallback_BeforeTheNextLowerQuality()
    {
        // Arrange
        var destPath = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.tmp");
        const string GoneHd = "https://nrodlzdf-a.akamaihd.net/de/zdf/film_6660k_p37v17.mp4";
        const string GoneSd = "https://nrodlzdf-a.akamaihd.net/de/zdf/film_3360k_p36v17.mp4";
        const string MirrorSd = "https://rodlzdf-a.akamaihd.net/de/zdf/film_3360k_p36v17.mp4";
        const string Low = "https://rodlzdf-a.akamaihd.net/de/zdf/film_808k_p11v17.mp4";
        var job = CreateJob(GoneHd, destPath, DownloadType.FFmpegDownload, new[] { GoneSd, Low });

        _validationServiceMock
            .Setup(s => s.ValidateUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        _validationServiceMock
            .Setup(s => s.ValidateUrlAsync(MirrorSd, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _validationServiceMock
            .Setup(s => s.ValidateUrlAsync(Low, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        var result = await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.True(result.Success);
        Assert.Equal(MirrorSd, job.DownloadItems.First().SourceUrl);
    }

    [Fact]
    public async Task ExecuteJobAsync_ShouldNotTryAnotherHost_WhenTheUrlIsNotOnZdf()
    {
        // Arrange
        var destPath = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.tmp");
        var job = CreateJob("https://ard.de/expired-hd.mp4", destPath, DownloadType.FFmpegDownload);

        _validationServiceMock
            .Setup(s => s.ValidateUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        // Act
        var result = await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.False(result.Success);
        _validationServiceMock.Verify(
            s => s.ValidateUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Once());
    }

    [Fact]
    public async Task ExecuteJobAsync_ShouldSkipTheWholeJobWithoutRecording_WhenTheVideoIsALiveStream()
    {
        // Arrange: reproduces a real server log - an event listed days before it aired pointed at
        // the broadcaster's live stream, ffmpeg recorded it without end, and every job behind it
        // in the (one-at-a-time) queue waited.
        var videoPath = Path.Combine(Path.GetTempPath(), $"video_{Guid.NewGuid():N}.mkv");
        var subtitlePath = Path.Combine(Path.GetTempPath(), $"subs_{Guid.NewGuid():N}.vtt");
        const string LiveUrl = "https://wdr-event.ard-mcdn.de/wdr/event12/hls/de/master1080p5000.m3u8";
        var job = CreateJob(LiveUrl, videoPath, DownloadType.FFmpegDownload);
        job.DownloadItems.Add(new DownloadItem
        {
            SourceUrl = "https://ard.de/subs.vtt",
            DestinationPath = subtitlePath,
            JobType = DownloadType.SubtitleDownload
        });

        _validationServiceMock
            .Setup(s => s.ValidateUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _liveStreamDetectorMock
            .Setup(d => d.IsLiveStreamAsync(LiveUrl, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        var result = await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.False(result.Success);
        var itemResult = Assert.Single(result.ItemResults);
        Assert.Contains("Livestream", itemResult.ErrorMessage, StringComparison.Ordinal);
        _fileDownloaderMock.As<IDownloadHandler>().Verify(
            h => h.ExecuteAsync(It.IsAny<DownloadItem>(), It.IsAny<DownloadJob>(),
                It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()),
            Times.Never());
        _nfoServiceMock.Verify(n => n.CreateNfo(It.IsAny<NfoDTO>()), Times.Never());
    }

    [Fact]
    public async Task ExecuteJobAsync_ShouldNotCheckSubtitlesForLiveStreams()
    {
        // Arrange
        var destPath = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.vtt");
        var job = CreateJob("https://ard.de/subs.vtt", destPath, DownloadType.SubtitleDownload);

        _validationServiceMock
            .Setup(s => s.ValidateUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        var result = await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.True(result.Success);
        _liveStreamDetectorMock.Verify(
            d => d.IsLiveStreamAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never());
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ExecuteJobAsync_ShouldRemoveTheReplacedForeignVideo_OnlyWhenItsAudioCameAlong(bool audioArrives, bool oldStays)
    {
        // Arrange: the German video replaces "Film.eng.mkv"; its subtitle fails either way.
        var dir = Path.Combine(Path.GetTempPath(), $"foreign_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var old = Path.Combine(dir, "Film.eng.mkv");
        var german = Path.Combine(dir, "Film.mkv");
        File.WriteAllText(old, "english");
        var job = new DownloadJob { ItemId = "film", Title = "Film", ItemInfo = new VideoInfo { Title = "Film" }, ReplacesForeignVideo = old };
        job.DownloadItems.Add(new DownloadItem { SourceUrl = "https://zdf.de/de.mp4", DestinationPath = german, JobType = DownloadType.FFmpegDownload });
        job.DownloadItems.Add(new DownloadItem { SourceUrl = old, DestinationPath = Path.Combine(dir, "Film.eng.mka"), Language = "eng", JobType = DownloadType.AudioExtraction });
        job.DownloadItems.Add(new DownloadItem { SourceUrl = "https://zdf.de/sub.vtt", DestinationPath = Path.Combine(dir, "Film.deu.vtt"), JobType = DownloadType.SubtitleDownload });
        _validationServiceMock.Setup(s => s.ValidateUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _fileDownloaderMock.As<IDownloadHandler>()
            .Setup(h => h.ExecuteAsync(It.IsAny<DownloadItem>(), It.IsAny<DownloadJob>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()))
            .Returns((DownloadItem item, DownloadJob _, IProgress<double> _, CancellationToken _) =>
            {
                switch (item.JobType)
                {
                    case DownloadType.FFmpegDownload:
                        File.WriteAllText(item.DestinationPath, "german");
                        return Task.FromResult(true);
                    case DownloadType.AudioExtraction when audioArrives:
                        item.DestinationPath = german + "#audio:eng";
                        return Task.FromResult(true);
                    default:
                        return Task.FromResult(false);
                }
            });
        try
        {
            // Act
            var result = await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), CancellationToken.None);

            // Assert
            Assert.False(result.Success);
            Assert.Equal(oldStays, File.Exists(old));
            Assert.True(File.Exists(german));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private (DownloadJob Job, string Dir, string Video, string Track, string Subtitle, string Obsolete) Upgrade(bool replaceOld)
    {
        // Laid out like a film: "Bond/Bond.mkv".
        var dir = Path.Combine(Path.GetTempPath(), $"upgrade_{Guid.NewGuid():N}", "Bond");
        Directory.CreateDirectory(dir);
        var video = Path.Combine(dir, "Bond.mkv");
        var track = Path.Combine(dir, "Bond.eng.mka");
        var subtitle = Path.Combine(dir, "Bond.deu.sdh.vtt");
        var obsolete = Path.Combine(dir, "Bond.deu.forced.vtt");
        foreach (var path in new[] { video, track, subtitle, obsolete })
        {
            File.WriteAllText(path, "old");
        }

        var newVideo = Path.Combine(dir, "Bond - 1080p.mkv");
        var job = new DownloadJob { ItemId = "bond", Title = "Bond", ItemInfo = new VideoInfo { Title = "Bond" } };
        job.DownloadItems.Add(new DownloadItem { SourceUrl = "https://zdf.de/hd.mp4", DestinationPath = newVideo, JobType = DownloadType.FFmpegDownload });
        job.DownloadItems.Add(new DownloadItem { SourceUrl = "https://zdf.de/eng_hd.mp4", DestinationPath = Path.Combine(dir, "Bond - 1080p.eng.mka"), JobType = DownloadType.AudioExtraction });
        job.DownloadItems.Add(new DownloadItem { SourceUrl = "https://zdf.de/sub.vtt", DestinationPath = Path.Combine(dir, "Bond - 1080p.deu.sdh.vtt"), JobType = DownloadType.SubtitleDownload });
        job.VersionUpgrade = new VersionUpgrade(video, newVideo, replaceOld, "270p", [video, track, subtitle, obsolete], replaceOld ? null : "a subtitle file is not the plugin's");

        _validationServiceMock
            .Setup(s => s.ValidateUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Every handler writes "new" to the path it is given.
        _fileDownloaderMock.As<IDownloadHandler>()
            .Setup(h => h.ExecuteAsync(It.IsAny<DownloadItem>(), It.IsAny<DownloadJob>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()))
            .Returns((DownloadItem item, DownloadJob _, IProgress<double> _, CancellationToken _) =>
            {
                File.WriteAllText(item.DestinationPath, "new");
                return Task.FromResult(true);
            });
        return (job, dir, video, track, subtitle, obsolete);
    }

    [Fact]
    public async Task ExecuteJobAsync_ShouldPutTheBetterVersionInPlace_WhenEverythingCameAlong()
    {
        // Arrange
        var (job, dir, video, track, subtitle, obsolete) = Upgrade(replaceOld: true);
        try
        {
            // Act
            var result = await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), CancellationToken.None);

            // Assert
            Assert.True(result.Success);
            Assert.All(new[] { video, track, subtitle }, p => Assert.Equal("new", File.ReadAllText(p)));
            Assert.False(File.Exists(obsolete));
            Assert.Equal(3, Directory.GetFiles(dir).Length);
            Assert.Equal(new[] { video, track, subtitle }.Order(), job.DownloadItems.Select(i => i.DestinationPath).Order());
            Assert.Equal(new[] { video, track, subtitle }.Order(), result.ItemResults.Select(r => r.DestinationPath).Order());
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(dir)!, recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteJobAsync_ShouldKeepBothVersions_AndLetTheBetterOneLead_WhenSomethingCouldNotComeAlong()
    {
        // Arrange
        var (job, dir, video, track, subtitle, obsolete) = Upgrade(replaceOld: false);
        try
        {
            // Act
            var result = await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), CancellationToken.None);

            // Assert: the old film is renamed to "Bond - 270p.*", the better one stays "Bond - 1080p.*".
            Assert.True(result.Success);
            var names = Directory.GetFiles(dir).Select(Path.GetFileName).Order(StringComparer.Ordinal);
            Assert.Equal(
                new[] { "Bond - 1080p.deu.sdh.vtt", "Bond - 1080p.eng.mka", "Bond - 1080p.mkv", "Bond - 270p.deu.forced.vtt", "Bond - 270p.deu.sdh.vtt", "Bond - 270p.eng.mka", "Bond - 270p.mkv" },
                names);
            Assert.Equal("old", File.ReadAllText(Path.Combine(dir, "Bond - 270p.mkv")));
            Assert.Equal("new", File.ReadAllText(Path.Combine(dir, "Bond - 1080p.mkv")));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(dir)!, recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteJobAsync_ShouldGiveBothVersionsThePreviewImage_WhenKeepingBoth()
    {
        // Arrange
        var (job, dir, _, _, _, _) = Upgrade(replaceOld: false);
        File.WriteAllText(Path.Combine(dir, "Bond-thumb.jpg"), "thumb");
        try
        {
            // Act
            var result = await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), CancellationToken.None);

            // Assert
            Assert.True(result.Success);
            Assert.False(File.Exists(Path.Combine(dir, "Bond-thumb.jpg")));
            Assert.Equal("thumb", File.ReadAllText(Path.Combine(dir, "Bond - 270p-thumb.jpg")));
            Assert.Equal("thumb", File.ReadAllText(Path.Combine(dir, "Bond - 1080p-thumb.jpg")));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(dir)!, recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteJobAsync_ShouldRemoveTheNewFilesAndKeepTheOldVersion_WhenOneFileFailsToDownload()
    {
        // Arrange
        var (job, dir, video, track, subtitle, obsolete) = Upgrade(replaceOld: true);
        _fileDownloaderMock.As<IDownloadHandler>()
            .Setup(h => h.ExecuteAsync(It.Is<DownloadItem>(i => i.JobType == DownloadType.SubtitleDownload), It.IsAny<DownloadJob>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        try
        {
            // Act
            var result = await _downloadManager.ExecuteJobAsync(job, Mock.Of<IProgress<double>>(), CancellationToken.None);

            // Assert
            Assert.False(result.Success);
            Assert.All(new[] { video, track, subtitle, obsolete }, p => Assert.Equal("old", File.ReadAllText(p)));
            Assert.Equal(4, Directory.GetFiles(dir).Length);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(dir)!, recursive: true);
        }
    }
}
