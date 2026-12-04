using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using MediathekView.Api.Models;
using MediathekView.Api.Models.ResourceItem;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public sealed class QualityUpgradeServiceTests : IDisposable
{
    private const string Base = "/de/zdf/26/12/film/1/film_a1a2_";
    private const string Hd = "https://nrodlzdf-a.akamaihd.net" + Base + "6660k_p37v17.mp4";
    private const string HdMirror = "https://rodlzdf-a.akamaihd.net" + Base + "6660k_p37v17.mp4";
    private const string Sd = "https://nrodlzdf-a.akamaihd.net" + Base + "3360k_p36v17.mp4";
    private const string Low = "https://rodlzdf-a.akamaihd.net" + Base + "808k_p11v17.mp4";

    private static readonly TimeSpan _length = TimeSpan.FromSeconds(7451.36);

    private readonly string _directory;
    private readonly string _videoPath;
    private readonly Mock<IDownloadHistoryRepository> _historyMock = new();
    private readonly Mock<IVideoQualitySelector> _selectorMock = new();
    private readonly Mock<IFFmpegService> _ffmpegMock = new();
    private readonly QualityUpgradeRejections _rejections = new(TimeProvider.System);
    private readonly QualityUpgradeService _service;
    private readonly Subscription _subscription;

    public QualityUpgradeServiceTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), $"upgrade_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_directory);
        _videoPath = Path.Combine(_directory, "James Bond 007 - Der Mann mit dem goldenen Colt.mkv");
        File.WriteAllText(_videoPath, "low quality");

        _subscription = new Subscription { Id = Guid.NewGuid(), Name = "Filme", Download = new DownloadSettings { UpgradeQuality = true } };

        // The selector hands the candidates back best first, as for "highest to lowest".
        _selectorMock
            .Setup(s => s.GetOrderedCandidatesAsync(It.IsAny<IReadOnlyList<VideoUrlDto>>(), It.IsAny<BaseDownloadSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<VideoUrlDto> urls, BaseDownloadSettings _, CancellationToken _) => urls.OrderByDescending(u => u.Quality).ToList());

        // What was downloaded on 3 December: the 808k file, after HD and SD answered 404.
        SetHistory(Low);
        SetProbe(_videoPath, 270, _length);

        _service = new QualityUpgradeService(_historyMock.Object, _selectorMock.Object, _ffmpegMock.Object, _rejections, Mock.Of<ILogger<QualityUpgradeService>>());
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    private static ResultItemDto Item() => new()
    {
        Id = "bond-colt",
        Title = "James Bond 007 - Der Mann mit dem goldenen Colt",
        Topic = "Filme",
        Channel = "ZDF",
        Description = string.Empty,
        VideoUrls = new[]
        {
            new VideoUrlDto { Url = Hd, Quality = 3 },
            new VideoUrlDto { Url = Sd, Quality = 2 },
            new VideoUrlDto { Url = Low, Quality = 1 },
        },
        SubtitleUrls = Array.Empty<SubtitleUrlDto>(),
        ExternalIds = Array.Empty<ExternalId>()
    };

    private void SetHistory(params string[] urls)
    {
        var entries = urls.Select((url, i) => new DownloadHistoryEntry
        {
            Id = i + 1,
            ItemId = "bond-colt",
            SubscriptionId = _subscription.Id,
            VideoUrl = url,
            DownloadPath = _videoPath,
            Title = "James Bond 007 - Der Mann mit dem goldenen Colt",
            Language = "deu"
        }).ToList();
        _historyMock
            .Setup(h => h.GetAllByItemIdAndSubscriptionIdAsync("bond-colt", _subscription.Id))
            .ReturnsAsync(entries);
    }

    private void SetProbe(string urlOrPath, int height, TimeSpan duration)
    {
        _ffmpegMock
            .Setup(f => f.GetMediaInfoAsync(urlOrPath, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LocalMediaInfo { FilePath = urlOrPath, Height = height, Duration = duration });
    }

    [Fact]
    public async Task TryBuildUpgradeJobAsync_ShouldReplaceTheFile_WhenHdHasTheSameLength()
    {
        // Arrange
        SetProbe(Hd, 1080, _length + TimeSpan.FromSeconds(0.6));

        // Act
        var job = await _service.TryBuildUpgradeJobAsync(_subscription, Item(), CancellationToken.None);

        // Assert
        var item = Assert.Single(job!.DownloadItems);
        Assert.Equal(Hd, item.SourceUrl);
        Assert.Equal(_videoPath, item.DestinationPath);
        Assert.Equal(_videoPath, item.ReplaceFilePath);
        Assert.Equal(_length, item.ExpectedDuration);
        Assert.Equal(DownloadType.FFmpegDownload, item.JobType);
        Assert.Null(job.NfoMetadata);
    }

    [Fact]
    public async Task TryBuildUpgradeJobAsync_ShouldNotQueueTheSameUpgradeTwice()
    {
        // Arrange: a second subscription run while the first upgrade still waits in the queue.
        SetProbe(Hd, 1080, _length);

        // Act
        var first = await _service.TryBuildUpgradeJobAsync(_subscription, Item(), CancellationToken.None);
        var second = await _service.TryBuildUpgradeJobAsync(_subscription, Item(), CancellationToken.None);

        // Assert
        Assert.NotNull(first);
        Assert.Null(second);
    }

    [Fact]
    public async Task TryBuildUpgradeJobAsync_ShouldTryTheOtherZdfServer_WhenHdIsGoneFromOne()
    {
        // Arrange: the case that caused the low quality in the first place.
        SetProbe(HdMirror, 1080, _length);

        // Act
        var job = await _service.TryBuildUpgradeJobAsync(_subscription, Item(), CancellationToken.None);

        // Assert
        Assert.Equal(HdMirror, Assert.Single(job!.DownloadItems).SourceUrl);
    }

    [Fact]
    public async Task TryBuildUpgradeJobAsync_ShouldNotReplace_WhenTheLengthDiffersByMoreThanOneSecond()
    {
        // Arrange
        SetProbe(Hd, 1080, _length + TimeSpan.FromSeconds(1.5));
        SetProbe(Sd, 720, _length - TimeSpan.FromSeconds(30));

        // Act
        var job = await _service.TryBuildUpgradeJobAsync(_subscription, Item(), CancellationToken.None);
        var secondRun = await _service.TryBuildUpgradeJobAsync(_subscription, Item(), CancellationToken.None);

        // Assert: turned down, and not probed again on the next run.
        Assert.Null(job);
        Assert.Null(secondRun);
        _ffmpegMock.Verify(f => f.GetMediaInfoAsync(Hd, It.IsAny<CancellationToken>()), Times.Once());
    }

    [Fact]
    public async Task TryBuildUpgradeJobAsync_ShouldFallBackToSd_WhenOnlySdIsReachable()
    {
        // Arrange
        SetProbe(Sd, 720, _length);

        // Act
        var job = await _service.TryBuildUpgradeJobAsync(_subscription, Item(), CancellationToken.None);

        // Assert
        Assert.Equal(Sd, Assert.Single(job!.DownloadItems).SourceUrl);
    }

    [Fact]
    public async Task TryBuildUpgradeJobAsync_ShouldNotReplace_WhenTheBetterVersionIsNotSharper()
    {
        // Arrange
        SetProbe(Hd, 270, _length);

        // Act
        var job = await _service.TryBuildUpgradeJobAsync(_subscription, Item(), CancellationToken.None);

        // Assert
        Assert.Null(job);
    }

    [Fact]
    public async Task TryBuildUpgradeJobAsync_ShouldNotProbeAnything_WhenTheBestQualityIsAlreadyOnDisk()
    {
        // Arrange: the history holds both the old and the upgraded URL.
        SetHistory(Low, HdMirror);

        // Act
        var job = await _service.TryBuildUpgradeJobAsync(_subscription, Item(), CancellationToken.None);

        // Assert
        Assert.Null(job);
        _ffmpegMock.Verify(f => f.GetMediaInfoAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Fact]
    public async Task TryBuildUpgradeJobAsync_ShouldDoNothing_WhenTheFileIsGone()
    {
        // Arrange
        File.Delete(_videoPath);
        SetProbe(Hd, 1080, _length);

        // Act
        var job = await _service.TryBuildUpgradeJobAsync(_subscription, Item(), CancellationToken.None);

        // Assert
        Assert.Null(job);
    }

    [Fact]
    public async Task TryBuildUpgradeJobAsync_ShouldUpgradeAnAudioTrackOfItsOwn_WhenSameLength()
    {
        // Arrange: ZDF's English version, a search result of its own stored only as "….eng.mka".
        const string EngHd = "https://nrodlzdf-a.akamaihd.net/de/zdf/film_a3a4_6660k_p37v17.mp4";
        const string EngLow = "https://rodlzdf-a.akamaihd.net/de/zdf/film_a3a4_808k_p11v17.mp4";
        var mkaPath = Path.Combine(_directory, "James Bond 007 - Der Mann mit dem goldenen Colt.eng.mka");
        File.WriteAllText(mkaPath, "low audio");
        _historyMock
            .Setup(h => h.GetAllByItemIdAndSubscriptionIdAsync("bond-colt-ov", _subscription.Id))
            .ReturnsAsync(new[] { new DownloadHistoryEntry { Id = 9, ItemId = "bond-colt-ov", SubscriptionId = _subscription.Id, VideoUrl = EngLow, DownloadPath = mkaPath, Title = "Bond", Language = "deu" } });
        SetProbe(mkaPath, 0, _length);
        SetProbe(EngHd, 1080, _length + TimeSpan.FromSeconds(0.3));
        var ov = Item() with
        {
            Id = "bond-colt-ov",
            VideoUrls = new[] { new VideoUrlDto { Url = EngHd, Quality = 3 }, new VideoUrlDto { Url = EngLow, Quality = 1 } }
        };

        // Act
        var job = await _service.TryBuildUpgradeJobAsync(_subscription, ov, CancellationToken.None);

        // Assert
        var item = Assert.Single(job!.DownloadItems);
        Assert.Equal(DownloadType.AudioExtraction, item.JobType);
        Assert.Equal(EngHd, item.SourceUrl);
        Assert.Equal(mkaPath, item.ReplaceFilePath);
        Assert.Equal("eng", item.Language);
        Assert.False(item.IsAudioDescription);
    }

    [Fact]
    public async Task TryBuildUpgradeJobAsync_ShouldTakeArdAudioTracksDerivedFromTheVideoAlong()
    {
        // Arrange: ARD derives the original version from the video URL ("_sendeton_" → "_originalversion_").
        const string ArdLow = "https://media.ard.example/film_sendeton_480.mp4";
        const string ArdHd = "https://media.ard.example/film_sendeton_1080.mp4";
        const string OvLow = "https://media.ard.example/film_originalversion_480.mp4";
        const string OvHd = "https://media.ard.example/film_originalversion_1080.mp4";
        var mkaPath = Path.Combine(_directory, "Film.eng.mka");
        File.WriteAllText(mkaPath, "low ov");
        _historyMock
            .Setup(h => h.GetAllByItemIdAndSubscriptionIdAsync("ard-film", _subscription.Id))
            .ReturnsAsync(new[]
            {
                new DownloadHistoryEntry { Id = 1, ItemId = "ard-film", SubscriptionId = _subscription.Id, VideoUrl = ArdLow, DownloadPath = _videoPath, Title = "Film", Language = "deu" },
                new DownloadHistoryEntry { Id = 2, ItemId = "ard-film", SubscriptionId = _subscription.Id, VideoUrl = OvLow, DownloadPath = mkaPath, Title = "Film", Language = "deu" },
            });
        SetProbe(ArdHd, 1080, _length);
        SetProbe(OvHd, 1080, _length);
        SetProbe(mkaPath, 0, _length);
        var ard = Item() with
        {
            Id = "ard-film",
            VideoUrls = new[] { new VideoUrlDto { Url = ArdHd, Quality = 3 }, new VideoUrlDto { Url = ArdLow, Quality = 1 } }
        };

        // Act
        var job = await _service.TryBuildUpgradeJobAsync(_subscription, ard, CancellationToken.None);

        // Assert
        Assert.Equal(2, job!.DownloadItems.Count);
        var track = Assert.Single(job.DownloadItems, i => i.JobType == DownloadType.AudioExtraction);
        Assert.Equal(OvHd, track.SourceUrl);
        Assert.Equal(mkaPath, track.ReplaceFilePath);
    }

    [Theory]
    [InlineData(false, QualitySelectionOrder.HighestToLowest, false)]
    [InlineData(true, QualitySelectionOrder.LowestToHighest, false)]
    [InlineData(true, QualitySelectionOrder.HighestToLowest, true)]
    public async Task TryBuildUpgradeJobAsync_ShouldOnlyUpgrade_WhenSwitchedOnAndHighestQualityIsPreferred(bool upgradeQuality, QualitySelectionOrder order, bool expectJob)
    {
        // Arrange
        SetProbe(Hd, 1080, _length);
        var subscription = _subscription with { Download = new DownloadSettings { UpgradeQuality = upgradeQuality, SelectionOrder = order } };

        // Act
        var job = await _service.TryBuildUpgradeJobAsync(subscription, Item(), CancellationToken.None);

        // Assert
        Assert.Equal(expectJob, job is not null);
    }
}
