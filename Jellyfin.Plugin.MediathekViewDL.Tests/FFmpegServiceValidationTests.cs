using System;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class FFmpegServiceValidationTests
{
    private const string TestUrl = "https://rodlzdf-a.akamaihd.net/de/zdf/video.mp4";
    private readonly Mock<IUrlValidationService> _validationMock;
    private readonly FFmpegService _service;

    public FFmpegServiceValidationTests()
    {
        _validationMock = new Mock<IUrlValidationService>();
        _service = new FFmpegService(new Mock<ILogger<FFmpegService>>().Object, new Mock<IMediaEncoder>().Object, _validationMock.Object);
    }

    [Fact]
    public async Task GetMediaInfoAsync_ShouldRethrow_WhenRunIsCancelled()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        _validationMock
            .Setup(v => v.ValidateUrlAsync(TestUrl, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TaskCanceledException("A task was canceled."));

        // Act
        var act = () => _service.GetMediaInfoAsync(TestUrl, cts.Token);

        // Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(act);
    }

    [Fact]
    public async Task GetMediaInfoAsync_ShouldReturnNull_WhenValidationTimesOutWithoutCancellation()
    {
        // Arrange
        _validationMock
            .Setup(v => v.ValidateUrlAsync(TestUrl, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout."));

        // Act
        var result = await _service.GetMediaInfoAsync(TestUrl, CancellationToken.None);

        // Assert
        Assert.Null(result);
    }
}
