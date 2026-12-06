using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Handlers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Sync;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using MediaBrowser.Controller;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public sealed class AudioResyncHandlerTests : IDisposable
{
    private const string RecordedUrl = "https://rodlzdf-a.akamaihd.net/de/zdf/film_a3a4_808k_p11v17.mp4";
    private const string BestUrl = "https://nrodlzdf-a.akamaihd.net/de/zdf/film_a3a4_6660k_p37v17.mp4";

    private readonly string _directory;
    private readonly string _videoPath;
    private readonly string _trackPath;
    private readonly Mock<IFFmpegService> _ffmpegMock = new();
    private readonly Mock<IAudioTrackSync> _soundMock = new();
    private readonly Mock<ILanguageVersionSync> _syncMock = new();
    private readonly Mock<IAudioTrackEmbedder> _embedderMock = new();
    private readonly QualityUpgradeRejections _rejections = new(TimeProvider.System);
    private readonly AudioResyncHandler _handler;

    public AudioResyncHandlerTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), $"resync_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_directory);
        _videoPath = Path.Combine(_directory, "Film.mkv");
        _trackPath = Path.Combine(_directory, "Film.eng.mka");
        File.WriteAllText(_videoPath, "german");
        File.WriteAllText(_trackPath, "english audio");

        var configProvider = new Mock<IConfigurationProvider>();
        var configuration = new PluginConfiguration();
        configProvider.SetupGet(p => p.Configuration).Returns(configuration);
        configProvider.SetupGet(p => p.ConfigurationOrNull).Returns(configuration);
        _embedderMock
            .Setup(e => e.EmbedAsync(It.IsAny<EmbedAudioRequest>(), It.IsAny<CancellationToken>()))
            .Returns((EmbedAudioRequest request, CancellationToken _) =>
            {
                File.WriteAllText(request.OutputPath, "german + english");
                return Task.FromResult(true);
            });
        _ffmpegMock
            .Setup(f => f.DownloadFileAsync(BestUrl, It.IsAny<string>(), It.IsAny<int>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>(), "eng", It.IsAny<bool>(), It.IsAny<MediaMetadata?>()))
            .Returns((string _, string output, int _, IProgress<double> _, CancellationToken _, string _, bool _, MediaMetadata? _) =>
            {
                File.WriteAllText(output, "english video");
                return Task.FromResult(true);
            });

        // By default the sound does not line up clearly, so the picture decides.
        _soundMock
            .Setup(s => s.MeasureAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SyncVerdict.Unknown);

        _handler = new AudioResyncHandler(
            Mock.Of<ILogger<AudioResyncHandler>>(),
            _ffmpegMock.Object,
            configProvider.Object,
            Mock.Of<IServerApplicationPaths>(),
            _soundMock.Object,
            _syncMock.Object,
            _embedderMock.Object,
            _rejections);
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    private (DownloadItem Item, DownloadJob Job) Job()
    {
        var item = new DownloadItem
        {
            SourceUrl = RecordedUrl,
            FallbackSourceUrls = [BestUrl, RecordedUrl],
            DestinationPath = _trackPath,
            ReplaceFilePath = _trackPath,
            Language = "eng",
            JobType = DownloadType.AudioResync
        };
        var job = new DownloadJob { ItemId = "film-eng", Title = "Film", ItemInfo = new VideoInfo { Title = "Film", Language = "deu" } };
        job.DownloadItems.Add(item);
        return (item, job);
    }

    private void SetVerdict(SyncVerdict verdict) =>
        _syncMock.Setup(s => s.MeasureAsync(_videoPath, RecordedUrl, LanguageVersionSync.NetworkWindow, It.IsAny<CancellationToken>())).ReturnsAsync(verdict);

    [Fact]
    public async Task ExecuteAsync_ShouldBuildTheTrackFileIntoTheVideoMovedByTheOffset_WithoutDownloadingAgain()
    {
        // Arrange: the source had 2.36 s more at the start - the track ran early.
        var (item, job) = Job();
        SetVerdict(SyncVerdict.Constant(2.36, [2.36, 2.36]));

        // Act
        var ok = await _handler.ExecuteAsync(item, job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.True(ok);
        Assert.Equal("german + english", File.ReadAllText(_videoPath));
        Assert.False(File.Exists(_trackPath));
        Assert.Equal(EmbeddedAudioTrack.HistoryPath(_videoPath, "eng"), item.DestinationPath);
        _embedderMock.Verify(e => e.EmbedAsync(
            It.Is<EmbedAudioRequest>(r => r.SourcePath == _trackPath && r.SourceUrl == RecordedUrl && r.Offset == 2.36 && r.LanguageCode == "eng" && r.IsOriginal),
            It.IsAny<CancellationToken>()));
        _ffmpegMock.Verify(f => f.DownloadFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<MediaMetadata?>()), Times.Never());
    }

    [Fact]
    public async Task ExecuteAsync_ShouldReplaceTheTrackByTheLanguageVersion_WhenTheSourceIsCutDifferently()
    {
        // Arrange
        var (item, job) = Job();
        SetVerdict(SyncVerdict.DifferentEdit([2.36, -3.4]));

        // Act
        var ok = await _handler.ExecuteAsync(item, job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        var versionPath = Path.Combine(_directory, "Film - Englisch.mkv");
        Assert.True(ok);
        Assert.Equal("english video", File.ReadAllText(versionPath));
        Assert.False(File.Exists(_trackPath));
        Assert.Equal("german", File.ReadAllText(_videoPath));
        Assert.Equal(versionPath, item.DestinationPath);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldLeaveTheTrackForAWhile_WhenTheOffsetCannotBeMeasured()
    {
        // Arrange
        var (item, job) = Job();
        SetVerdict(SyncVerdict.Unknown);

        // Act
        var ok = await _handler.ExecuteAsync(item, job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.True(ok);
        Assert.Equal("english audio", File.ReadAllText(_trackPath));
        Assert.Equal("german", File.ReadAllText(_videoPath));
        Assert.True(_rejections.IsRejected(AudioResyncHandler.RejectionKey(_trackPath)));
    }

    [Fact]
    public async Task ExecuteAsync_ShouldSynchroniseBySound_WithoutReadingAnythingFromTheBroadcaster()
    {
        // Arrange
        var (item, job) = Job();
        _soundMock.Setup(s => s.MeasureAsync(_videoPath, _trackPath, It.IsAny<CancellationToken>())).ReturnsAsync(SyncVerdict.Constant(2.361, [2.36, 2.361]));

        // Act
        var ok = await _handler.ExecuteAsync(item, job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.True(ok);
        Assert.False(File.Exists(_trackPath));
        _embedderMock.Verify(e => e.EmbedAsync(It.Is<EmbedAudioRequest>(r => r.Offset == 2.361 && r.SourcePath == _trackPath), It.IsAny<CancellationToken>()));
        _syncMock.Verify(s => s.MeasureAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<double>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Fact]
    public async Task ExecuteAsync_ShouldLeaveTheTrack_WhenTheSoundIsUnclearAndTheSourceIsNoLongerOffered()
    {
        // Arrange
        var (item, job) = Job();
        item.SourceUrl = string.Empty;

        // Act
        var ok = await _handler.ExecuteAsync(item, job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.True(ok);
        Assert.Equal("english audio", File.ReadAllText(_trackPath));
        Assert.True(_rejections.IsRejected(AudioResyncHandler.RejectionKey(_trackPath)));
        _syncMock.Verify(s => s.MeasureAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<double>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Fact]
    public async Task ExecuteAsync_ShouldRemoveTheTrackFile_WhenTheVideoAlreadyHoldsThatLanguageBuiltIn()
    {
        // Arrange
        var (item, job) = Job();
        _embedderMock.Setup(e => e.ContainsTrackAsync(_videoPath, "eng", false, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        // Act
        var ok = await _handler.ExecuteAsync(item, job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.True(ok);
        Assert.False(File.Exists(_trackPath));
        Assert.Equal("german", File.ReadAllText(_videoPath));
        _embedderMock.Verify(e => e.EmbedAsync(It.IsAny<EmbedAudioRequest>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Fact]
    public void VideoTracks_ShouldRecogniseAPluginTrack_ByItsOffsetTag_EvenWithAnEmptySource()
    {
        // Arrange: written by 0.0.0.43 when synchronising by sound without a source.
        var json = "{\"streams\":[{\"index\":2,\"codec_type\":\"audio\",\"disposition\":{\"visual_impaired\":0},\"tags\":{\"language\":\"eng\",\"MVDL_OFFSET\":\"2.36\"}}]}";

        // Act
        var track = Assert.Single(VideoTracks.Parse(json)!);

        // Assert
        Assert.True(track.IsPluginTrack);
    }

    [Fact]
    public void VideoTracks_ShouldLeaveTheLanguageEmpty_ForAnUndeterminedTrack()
    {
        // Arrange: Matroska does not write "und" - the track has no language tag.
        var json = "{\"streams\":[{\"index\":2,\"codec_type\":\"audio\",\"tags\":{\"MVDL_SOURCE\":\"https://example.org/en.mp4\"}}]}";

        // Act
        var track = Assert.Single(VideoTracks.Parse(json)!);

        // Assert: counted as the plugin's undetermined track by the embedder.
        Assert.True(track.IsPluginTrack);
        Assert.Null(track.Language);
    }
}
