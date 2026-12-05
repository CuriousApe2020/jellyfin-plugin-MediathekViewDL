using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Handlers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using MediaBrowser.Controller;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public sealed class FFmpegDownloadHandlerReplaceTests : IDisposable
{
    private static readonly TimeSpan _length = TimeSpan.FromMinutes(124);

    private readonly string _directory;
    private readonly string _videoPath;
    private readonly Mock<IFFmpegService> _ffmpegMock = new();
    private readonly QualityUpgradeRejections _rejections = new(TimeProvider.System);
    private readonly FFmpegDownloadHandler _handler;
    private readonly List<string[]> _ffmpegCalls = new();
    private string _oldTracks = "0,video\n1,audio,deu\n";
    private string _newTracks = "0,video\n1,audio,deu\n";

    public FFmpegDownloadHandlerReplaceTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), $"replace_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_directory);
        _videoPath = Path.Combine(_directory, "Film.mkv");
        File.WriteAllText(_videoPath, "old 270p");

        var configProvider = new Mock<IConfigurationProvider>();
        var configuration = new PluginConfiguration();
        configProvider.SetupGet(p => p.Configuration).Returns(configuration);
        configProvider.SetupGet(p => p.ConfigurationOrNull).Returns(configuration);

        // The download writes "new 1080p" to whatever temp file it is given.
        _ffmpegMock
            .Setup(f => f.DownloadFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<MediaMetadata?>()))
            .Returns((string _, string output, int _, IProgress<double> _, CancellationToken _, string _, bool _, MediaMetadata? _) =>
            {
                File.WriteAllText(output, "new 1080p");
                return Task.FromResult(true);
            });
        _ffmpegMock
            .Setup(f => f.GetMediaInfoAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string path, CancellationToken _) => new LocalMediaInfo { FilePath = path, Height = 1080, Duration = _length });

        // ffprobe lists the old file's stream types; ffmpeg's merge writes its output file.
        _ffmpegMock
            .Setup(f => f.ExecuteFFmpegAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<IProgress<double>?>()))
            .Returns((IEnumerable<string> args, CancellationToken _, bool useProbe, IProgress<double>? _) =>
            {
                var list = args.ToArray();
                if (useProbe)
                {
                    return Task.FromResult((0, list[^1] == _videoPath ? _oldTracks : _newTracks, string.Empty));
                }

                _ffmpegCalls.Add(list);
                File.WriteAllText(list[^1], "new 1080p + old subtitles");
                return Task.FromResult((0, string.Empty, string.Empty));
            });

        _handler = new FFmpegDownloadHandler(
            Mock.Of<ILogger<FFmpegDownloadHandler>>(),
            _ffmpegMock.Object,
            configProvider.Object,
            Mock.Of<IServerApplicationPaths>(),
            _rejections);
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    private (DownloadItem Item, DownloadJob Job) Upgrade(TimeSpan expected)
    {
        var item = new DownloadItem
        {
            SourceUrl = "https://rodlzdf-a.akamaihd.net/de/zdf/film_6660k_p37v17.mp4",
            DestinationPath = _videoPath,
            ReplaceFilePath = _videoPath,
            ExpectedDuration = expected,
            JobType = DownloadType.FFmpegDownload
        };
        var job = new DownloadJob { ItemId = "film", Title = "Film", ItemInfo = new VideoInfo { Title = "Film", Language = "deu" } };
        job.DownloadItems.Add(item);
        return (item, job);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldRethrow_WhenTheUserCancelsTheDownloads()
    {
        // Arrange
        var (item, job) = Upgrade(_length);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        _ffmpegMock
            .Setup(f => f.DownloadFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<MediaMetadata?>()))
            .ThrowsAsync(new TaskCanceledException("A task was canceled."));

        // Act
        var act = () => _handler.ExecuteAsync(item, job, Mock.Of<IProgress<double>>(), cts.Token);

        // Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(act);
        Assert.Equal("old 270p", File.ReadAllText(_videoPath));
    }

    [Fact]
    public async Task ExecuteAsync_ShouldReplaceTheOldFile_WhenItHasNoSubtitlesInside()
    {
        // Arrange
        var (item, job) = Upgrade(_length + TimeSpan.FromSeconds(0.03));

        // Act
        var ok = await _handler.ExecuteAsync(item, job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.True(ok);
        Assert.Equal("new 1080p", File.ReadAllText(_videoPath));
        Assert.Empty(_ffmpegCalls);
        Assert.Equal(new[] { "Film.mkv" }, Directory.GetFiles(_directory).Select(Path.GetFileName));
    }

    [Fact]
    public async Task ExecuteAsync_ShouldCarryOverEmbeddedSubtitles_WhenTheOldFileHasThem()
    {
        // Arrange
        _oldTracks = "0,video\n1,audio,deu\n2,subtitle,deu\n3,subtitle,eng\n";
        var (item, job) = Upgrade(_length);

        // Act
        var ok = await _handler.ExecuteAsync(item, job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.True(ok);
        Assert.Equal("new 1080p + old subtitles", File.ReadAllText(_videoPath));
        var args = Assert.Single(_ffmpegCalls);
        Assert.Contains("1:2", args);
        Assert.Contains("1:3", args);
        Assert.Contains("0:0", args);
        Assert.Equal("copy", args[Array.IndexOf(args, "-c") + 1]);
        Assert.Equal(new[] { "Film.mkv" }, Directory.GetFiles(_directory).Select(Path.GetFileName));
    }

    [Fact]
    public async Task ExecuteAsync_ShouldKeepTheOldFile_WhenItsTracksCannotBeListed()
    {
        // Arrange
        _ffmpegMock
            .Setup(f => f.ExecuteFFmpegAsync(It.Is<IEnumerable<string>>(a => a.Last() == _videoPath), It.IsAny<CancellationToken>(), true, It.IsAny<IProgress<double>?>()))
            .ReturnsAsync((1, string.Empty, "probe failed"));
        var (item, job) = Upgrade(_length);

        // Act
        var ok = await _handler.ExecuteAsync(item, job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.False(ok);
        Assert.Equal("old 270p", File.ReadAllText(_videoPath));
    }

    [Fact]
    public async Task ExecuteAsync_ShouldKeepTheOldFile_WhenTheDownloadHasAnotherLength()
    {
        // Arrange: probed equal, but the finished download turns out 3 s shorter.
        var (item, job) = Upgrade(_length + TimeSpan.FromSeconds(3));

        // Act
        var ok = await _handler.ExecuteAsync(item, job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.False(ok);
        Assert.Equal("old 270p", File.ReadAllText(_videoPath));
        Assert.True(_rejections.IsRejected("film"));
        Assert.Equal(new[] { "Film.mkv" }, Directory.GetFiles(_directory).Select(Path.GetFileName));
    }

    [Fact]
    public async Task ExecuteAsync_ShouldKeepTheOldFile_WhenTheSubtitlesCannotBeCarriedOver()
    {
        // Arrange
        _oldTracks = "0,video\n1,audio,deu\n2,subtitle,deu\n";
        _ffmpegMock
            .Setup(f => f.ExecuteFFmpegAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>(), false, It.IsAny<IProgress<double>?>()))
            .ReturnsAsync((1, string.Empty, "merge failed"));
        var (item, job) = Upgrade(_length);

        // Act
        var ok = await _handler.ExecuteAsync(item, job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.False(ok);
        Assert.Equal("old 270p", File.ReadAllText(_videoPath));
        Assert.Equal(new[] { "Film.mkv" }, Directory.GetFiles(_directory).Select(Path.GetFileName));
    }
}
