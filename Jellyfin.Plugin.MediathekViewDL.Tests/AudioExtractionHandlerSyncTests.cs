using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Handlers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Sync;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using MediaBrowser.Controller;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public sealed class AudioExtractionHandlerSyncTests : IDisposable
{
    private const string EnglishUrl = "https://rodlzdf-a.akamaihd.net/de/zdf/film_a3a4_6660k_p37v17.mp4";

    private readonly string _directory;
    private readonly string _videoPath;
    private readonly Mock<IFFmpegService> _ffmpegMock = new();
    private readonly Mock<ILanguageVersionSync> _syncMock = new();
    private readonly Mock<IAudioTrackEmbedder> _embedderMock = new();
    private readonly Mock<IAudioTrackSync> _soundMock = new();
    private readonly AudioExtractionHandler _handler;

    public AudioExtractionHandlerSyncTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), $"sync_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_directory);
        _videoPath = Path.Combine(_directory, "Film.mkv");
        File.WriteAllText(_videoPath, "german");

        var configProvider = new Mock<IConfigurationProvider>();
        var configuration = new PluginConfiguration();
        configProvider.SetupGet(p => p.Configuration).Returns(configuration);
        configProvider.SetupGet(p => p.ConfigurationOrNull).Returns(configuration);

        // The language version downloads as a video with picture.
        _ffmpegMock
            .Setup(f => f.DownloadFileAsync(EnglishUrl, It.IsAny<string>(), It.IsAny<int>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>(), "eng", It.IsAny<bool>(), It.IsAny<MediaMetadata?>()))
            .Returns((string _, string output, int _, IProgress<double> _, CancellationToken _, string _, bool _, MediaMetadata? _) =>
            {
                File.WriteAllText(output, "english");
                return Task.FromResult(true);
            });
        _ffmpegMock
            .Setup(f => f.GetMediaInfoAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string path, CancellationToken _) => new LocalMediaInfo { FilePath = path, Height = 1080, Duration = TimeSpan.FromMinutes(100) });
        _embedderMock
            .Setup(e => e.EmbedAsync(It.IsAny<EmbedAudioRequest>(), It.IsAny<CancellationToken>()))
            .Returns((EmbedAudioRequest request, CancellationToken _) =>
            {
                File.WriteAllText(request.OutputPath, "german + english");
                return Task.FromResult(true);
            });

        _soundMock
            .Setup(s => s.MeasureAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SyncVerdict.Unknown);

        _handler = new AudioExtractionHandler(
            Mock.Of<ILogger<AudioExtractionHandler>>(),
            _ffmpegMock.Object,
            configProvider.Object,
            Mock.Of<IServerApplicationPaths>(),
            new QualityUpgradeRejections(TimeProvider.System),
            _syncMock.Object,
            _embedderMock.Object,
            _soundMock.Object);
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    private (DownloadItem Audio, DownloadJob Job) Job()
    {
        var job = new DownloadJob { ItemId = "film", Title = "Film", ItemInfo = new VideoInfo { Title = "Film", Language = "deu" } };
        job.DownloadItems.Add(new DownloadItem { SourceUrl = "https://example.org/de.mp4", DestinationPath = _videoPath, JobType = DownloadType.FFmpegDownload });
        var audio = new DownloadItem { SourceUrl = EnglishUrl, DestinationPath = Path.Combine(_directory, "Film.eng.mka"), Language = "eng", JobType = DownloadType.AudioExtraction };
        job.DownloadItems.Add(audio);
        return (audio, job);
    }

    private void SetVerdict(SyncVerdict verdict) =>
        _syncMock.Setup(s => s.MeasureAsync(_videoPath, It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(verdict);

    [Fact]
    public async Task ExecuteAsync_ShouldBuildTheTrackIntoTheVideo_WhenOneShiftFitsTheWholeFilm()
    {
        // Arrange: the English version has a 2.36 s longer intro.
        var (audio, job) = Job();
        SetVerdict(SyncVerdict.Constant(2.36, [2.36, 2.36, 2.36, 2.36]));

        // Act
        var ok = await _handler.ExecuteAsync(audio, job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.True(ok);
        Assert.Equal("german + english", File.ReadAllText(_videoPath));
        Assert.Equal(EmbeddedAudioTrack.HistoryPath(_videoPath, "eng"), audio.DestinationPath);
        Assert.False(File.Exists(Path.Combine(_directory, "Film.eng.mka")));
        _embedderMock.Verify(e => e.EmbedAsync(
            It.Is<EmbedAudioRequest>(r => r.VideoPath == _videoPath && r.Offset == 2.36 && r.LanguageCode == "eng" && r.IsOriginal && r.SourceUrl == EnglishUrl),
            It.IsAny<CancellationToken>()));
        Assert.Single(Directory.GetFiles(_directory));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_ShouldUseAVideoOnDisk_WithoutDownloadingOrDeletingIt(bool fits)
    {
        // Arrange: the English video already on disk is the source.
        var english = Path.Combine(_directory, "Film.eng.mkv");
        File.WriteAllText(english, "english");
        var (audio, job) = Job();
        audio.SourceUrl = english;
        SetVerdict(fits ? SyncVerdict.Constant(0.5, [0.5, 0.5, 0.5, 0.5]) : SyncVerdict.DifferentEdit([0.5, 3.0]));

        // Act
        var ok = await _handler.ExecuteAsync(audio, job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert: built in (the old file stays for the job to remove), or moved to the version name.
        Assert.True(ok);
        _ffmpegMock.Verify(f => f.DownloadFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<MediaMetadata?>()), Times.Never());
        if (fits)
        {
            Assert.Equal("german + english", File.ReadAllText(_videoPath));
            Assert.Equal("english", File.ReadAllText(english));
        }
        else
        {
            Assert.False(File.Exists(english));
            Assert.Equal("english", File.ReadAllText(Path.Combine(_directory, "Film - Englisch.mkv")));
        }
    }

    [Theory]
    [InlineData(SyncKind.DifferentEdit)]
    [InlineData(SyncKind.Unknown)]
    public async Task ExecuteAsync_ShouldKeepTheLanguageVersionAsAVideoOfItsOwn_WhenNoSingleShiftFits(SyncKind kind)
    {
        // Arrange
        var (audio, job) = Job();
        SetVerdict(kind == SyncKind.DifferentEdit ? SyncVerdict.DifferentEdit([2.36, -3.4]) : SyncVerdict.Unknown);

        // Act
        var ok = await _handler.ExecuteAsync(audio, job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        var versionPath = Path.Combine(_directory, "Film - Englisch.mkv");
        Assert.True(ok);
        Assert.Equal(versionPath, audio.DestinationPath);
        Assert.Equal("english", File.ReadAllText(versionPath));
        Assert.Equal("german", File.ReadAllText(_videoPath));
        _embedderMock.Verify(e => e.EmbedAsync(It.IsAny<EmbedAudioRequest>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Fact]
    public async Task ExecuteAsync_ShouldNotAddTheTrackTwice_WhenTheVideoAlreadyHoldsIt()
    {
        // Arrange
        var (audio, job) = Job();
        _embedderMock.Setup(e => e.ContainsTrackAsync(_videoPath, "eng", false, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        // Act
        var ok = await _handler.ExecuteAsync(audio, job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.True(ok);
        Assert.Equal(EmbeddedAudioTrack.HistoryPath(_videoPath, "eng"), audio.DestinationPath);
        _ffmpegMock.Verify(f => f.DownloadFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<MediaMetadata?>()), Times.Never());
    }

    [Fact]
    public async Task ExecuteAsync_ShouldStoreTheTrackNextToTheVideo_WhenTheSourceHasNoPicture()
    {
        // Arrange
        var (audio, job) = Job();
        _ffmpegMock
            .Setup(f => f.GetMediaInfoAsync(It.Is<string>(p => p != _videoPath), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string path, CancellationToken _) => new LocalMediaInfo { FilePath = path, Duration = TimeSpan.FromMinutes(100) });
        // Stored with the original-language flag, as the old way did.
        _ffmpegMock
            .Setup(f => f.RetagAudioLanguageAsync(It.IsAny<string>(), It.IsAny<string>(), "eng", true, It.IsAny<CancellationToken>()))
            .Returns((string _, string output, string _, bool _, CancellationToken _) =>
            {
                File.WriteAllText(output, "english audio");
                return Task.FromResult(true);
            });

        // Act
        var ok = await _handler.ExecuteAsync(audio, job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.True(ok);
        Assert.Equal("english audio", File.ReadAllText(Path.Combine(_directory, "Film.eng.mka")));
        _syncMock.Verify(s => s.MeasureAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Fact]
    public void FindVideo_ShouldFindTheVideoNextToTheTrack_WhenTheJobAddsToAnExistingEpisode()
    {
        // Arrange: no video in the job - an audio description added to an episode already on disk.
        var job = new DownloadJob { ItemId = "film-ad", Title = "Film", ItemInfo = new VideoInfo { Title = "Film", Language = "deu" } };
        var audio = new DownloadItem { SourceUrl = EnglishUrl, DestinationPath = Path.Combine(_directory, "Film.eng.mka"), Language = "eng", JobType = DownloadType.AudioExtraction };
        job.DownloadItems.Add(audio);

        // Act
        var video = AudioExtractionHandler.FindVideo(audio, job);

        // Assert
        Assert.Equal(_videoPath, video);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldKeepTheTrackFile_ForAQualityUpgrade()
    {
        // Arrange: an upgrade replaces the existing track file in place.
        var (audio, job) = Job();
        audio.ReplaceFilePath = audio.DestinationPath;
        File.WriteAllText(audio.DestinationPath, "old english");
        _ffmpegMock
            .Setup(f => f.ExtractAudioFromWebAsync(EnglishUrl, It.IsAny<string>(), "eng", It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()))
            .Returns((string _, string output, string _, bool _, bool _, bool _, IProgress<double> _, CancellationToken _) =>
            {
                File.WriteAllText(output, "better english");
                return Task.FromResult(true);
            });

        // Act
        var ok = await _handler.ExecuteAsync(audio, job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.True(ok);
        Assert.Equal("better english", File.ReadAllText(audio.DestinationPath));
        _syncMock.Verify(s => s.MeasureAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Fact]
    public async Task ExecuteAsync_ShouldFail_WhenTheJobsVideoDidNotArrive()
    {
        // Arrange
        var (audio, job) = Job();
        File.Delete(_videoPath);

        // Act
        var ok = await _handler.ExecuteAsync(audio, job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.False(ok);
        Assert.Empty(Directory.GetFiles(_directory));
        _ffmpegMock.Verify(f => f.ExtractAudioFromWebAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Fact]
    public void HistoryPath_ShouldBeReadBack()
    {
        // Arrange
        var path = EmbeddedAudioTrack.HistoryPath("/media/Filme/Film/Film.mkv", "eng");

        // Act
        var parsed = EmbeddedAudioTrack.TryParse(path, out var video, out var language);

        // Assert
        Assert.True(parsed);
        Assert.Equal("/media/Filme/Film/Film.mkv", video);
        Assert.Equal("eng", language);
        Assert.False(EmbeddedAudioTrack.TryParse("/media/Filme/Film/Film.eng.mka", out _, out _));
    }

    [Theory]
    [InlineData("eng", false, "Film - Englisch.mkv")]
    [InlineData("fra", false, "Film - Französisch.mkv")]
    [InlineData("deu", true, "Film - Deutsch (Audiodeskription).mkv")]
    [InlineData("xyz", false, "Film - xyz.mkv")]
    public void LanguageVersionPath_ShouldNameTheVersionByItsLanguage(string language, bool audioDescription, string expected)
    {
        // Arrange
        var video = Path.Combine("/media/Filme/Film", "Film.mkv");

        // Act
        var path = EmbeddedAudioTrack.LanguageVersionPath(video, language, audioDescription);

        // Assert
        Assert.Equal(Path.Combine("/media/Filme/Film", expected), path);
    }

    [Fact]
    public void TrackMetadata_ShouldTagTheTrackAsThePlugins()
    {
        // Arrange
        var request = new EmbedAudioRequest("/v.mkv", "/s.mkv", EnglishUrl, "/o.mkv", -1.5, "eng", IsOriginal: true, IsAudioDescription: false, CleanLabel: true);

        // Act
        var args = AudioTrackEmbedder.TrackMetadata(request, 1);

        // Assert
        Assert.Equal(
            [
                "-metadata:s:a:1", "language=eng",
                "-metadata:s:a:1", $"MVDL_SOURCE={EnglishUrl}",
                "-metadata:s:a:1", "MVDL_OFFSET=-1.5",
                "-metadata:s:a:1", "title=", "-metadata:s:a:1", "HANDLER_NAME=",
                "-disposition:a:1", "original"
            ],
            args);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldBuildTheTrackIn_WhenThePictureCannotTellButTheSoundLinesUp()
    {
        // Arrange: a static scene - too few cuts; music and effects line up at 2.36 s.
        var (audio, job) = Job();
        SetVerdict(SyncVerdict.Unknown);
        _soundMock.Setup(s => s.MeasureAsync(_videoPath, It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(SyncVerdict.Constant(2.36, [2.36, 2.36]));

        // Act
        var ok = await _handler.ExecuteAsync(audio, job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.True(ok);
        Assert.Equal(EmbeddedAudioTrack.HistoryPath(_videoPath, "eng"), audio.DestinationPath);
        Assert.False(File.Exists(Path.Combine(_directory, "Film - Englisch.mkv")));
        _embedderMock.Verify(e => e.EmbedAsync(It.Is<EmbedAudioRequest>(r => r.Offset == 2.36), It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task ExecuteAsync_ShouldKeepTheVersion_WhenThePictureShowsADifferentEdit_WhateverTheSoundSays()
    {
        // Arrange
        var (audio, job) = Job();
        SetVerdict(SyncVerdict.DifferentEdit([2.36, -3.4]));
        _soundMock.Setup(s => s.MeasureAsync(_videoPath, It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(SyncVerdict.Constant(2.36, [2.36, 2.36]));

        // Act
        await _handler.ExecuteAsync(audio, job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.Equal(Path.Combine(_directory, "Film - Englisch.mkv"), audio.DestinationPath);
        _soundMock.Verify(s => s.MeasureAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Fact]
    public async Task ExecuteAsync_ShouldNameAnUndeterminedBuiltInTrack_InsteadOfDownloadingItAgain()
    {
        // Arrange: built in earlier as "und", the language is known now.
        var (audio, job) = Job();
        _embedderMock.Setup(e => e.RetagUndefinedAsync(_videoPath, "eng", false, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        // Act
        var ok = await _handler.ExecuteAsync(audio, job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.True(ok);
        Assert.Equal(EmbeddedAudioTrack.HistoryPath(_videoPath, "eng"), audio.DestinationPath);
        _ffmpegMock.Verify(f => f.DownloadFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<MediaMetadata?>()), Times.Never());
    }

    [Fact]
    public async Task ExecuteAsync_ShouldNotRecreateATrackFile_ThatAnUpgradeWasToReplaceButIsGone()
    {
        // Arrange: a track check built the file into the video while this upgrade waited.
        var (audio, job) = Job();
        audio.ReplaceFilePath = audio.DestinationPath;

        // Act
        var ok = await _handler.ExecuteAsync(audio, job, Mock.Of<IProgress<double>>(), CancellationToken.None);

        // Assert
        Assert.True(ok);
        Assert.False(File.Exists(audio.DestinationPath));
        _ffmpegMock.Verify(f => f.ExtractAudioFromWebAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Theory]
    [InlineData("Film.eng.mka")]
    [InlineData("Film [AD].deu.mka")]
    public void FindVideoNextTo_ShouldPickTheGermanVideo_WhenAnEnglishOneLiesNextToIt(string trackName)
    {
        // Arrange: "Film.eng.mka" matches the names of both videos; in the English one it would be
        // the same audio twice. The audio description is German like the German video.
        File.WriteAllText(Path.Combine(_directory, "Film.eng.mkv"), "english");

        // Act
        var video = AudioExtractionHandler.FindVideoNextTo(Path.Combine(_directory, trackName));

        // Assert
        Assert.Equal(_videoPath, video);
    }

    [Fact]
    public void FindVideoNextTo_ShouldFindTheVideoOfAnAudioDescriptionTrack()
    {
        // Arrange
        var track = Path.Combine(_directory, "Film [AD].deu.mka");

        // Act
        var video = AudioExtractionHandler.FindVideoNextTo(track);

        // Assert
        Assert.Equal(_videoPath, video);
    }

    [Fact]
    public void TrackMetadata_ShouldNeverWriteAnEmptySource()
    {
        // Arrange: synchronised by sound for a programme no longer offered.
        var request = new EmbedAudioRequest("/v.mkv", "/s.mka", string.Empty, "/o.mkv", 2.36, "eng", IsOriginal: true, IsAudioDescription: false, CleanLabel: false);

        // Act
        var args = AudioTrackEmbedder.TrackMetadata(request, 1);

        // Assert
        Assert.Contains($"MVDL_SOURCE={EmbeddedAudioTrack.UnknownSource}", args);
    }
}
