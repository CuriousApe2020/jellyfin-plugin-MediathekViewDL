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
    private const string Zdf = "https://nrodlzdf-a.akamaihd.net/de/zdf/26/12/film/1/film_";
    private const string ZdfMirror = "https://rodlzdf-a.akamaihd.net/de/zdf/26/12/film/1/film_";
    private const string Hd = Zdf + "a1a2_6660k_p37v17.mp4";
    private const string HdMirror = ZdfMirror + "a1a2_6660k_p37v17.mp4";
    private const string Sd = Zdf + "a1a2_3360k_p36v17.mp4";
    private const string Low = ZdfMirror + "a1a2_808k_p11v17.mp4";
    private const string EngHd = Zdf + "a3a4_6660k_p37v17.mp4";
    private const string EngLow = ZdfMirror + "a3a4_808k_p11v17.mp4";

    private static readonly TimeSpan _length = TimeSpan.FromSeconds(7451.36);

    private readonly string _directory;
    private readonly string _videoPath;
    private readonly string _engPath;
    private readonly Mock<IDownloadHistoryRepository> _historyMock = new();
    private readonly Mock<IVideoQualitySelector> _selectorMock = new();
    private readonly Mock<IFFmpegService> _ffmpegMock = new();
    private readonly Mock<IHlsSubtitleTrackReader> _hlsReaderMock = new();
    private readonly Mock<IArdSubtitleTrackReader> _ardReaderMock = new();
    private readonly QualityUpgradeRejections _rejections = new(TimeProvider.System);
    private readonly QualityUpgradeService _service;
    private readonly Subscription _subscription;
    private string _oldVideoTracks = "0,video\n1,audio,deu\n";

    public QualityUpgradeServiceTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), $"upgrade_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_directory);
        _videoPath = Path.Combine(_directory, "Bond.mkv");
        _engPath = Path.Combine(_directory, "Bond.eng.mka");
        File.WriteAllText(_videoPath, "low video");

        _subscription = new Subscription { Id = Guid.NewGuid(), Name = "Filme", Download = new DownloadSettings { UpgradeQuality = true } };

        _selectorMock
            .Setup(s => s.GetOrderedCandidatesAsync(It.IsAny<IReadOnlyList<VideoUrlDto>>(), It.IsAny<BaseDownloadSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<VideoUrlDto> urls, BaseDownloadSettings _, CancellationToken _) => urls.OrderByDescending(u => u.Quality).ToList());
        _ffmpegMock
            .Setup(f => f.ExecuteFFmpegAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>(), true, It.IsAny<IProgress<double>?>()))
            .ReturnsAsync(() => (0, _oldVideoTracks, string.Empty));
        _hlsReaderMock
            .Setup(r => r.GetSubtitleTracksAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<HlsSubtitleTrack>());
        _ardReaderMock
            .Setup(r => r.GetSubtitleTracksAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<ArdSubtitleTrack>());

        // What was downloaded on 3 December: the 808k video, after HD and SD answered 404.
        Record("bond", Low, _videoPath);
        SetProbe(_videoPath, 270, _length);

        var subtitles = new SubtitleJobBuilder(_hlsReaderMock.Object, _ardReaderMock.Object, Mock.Of<ILogger<SubtitleJobBuilder>>());
        _service = new QualityUpgradeService(_historyMock.Object, _selectorMock.Object, _ffmpegMock.Object, subtitles, _rejections, Mock.Of<ILogger<QualityUpgradeService>>());
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    private static ResultItemDto Item(string id, string subtitleUrl = "", params (string Url, int Quality)[] urls) => new()
    {
        Id = id,
        Title = "James Bond 007 - Der Mann mit dem goldenen Colt",
        Topic = "Filme",
        Channel = "ZDF",
        Description = string.Empty,
        VideoUrls = urls.Select(u => new VideoUrlDto { Url = u.Url, Quality = u.Quality }).ToArray(),
        // As MediathekView's converter lists a ZDF subtitle: the EBU-TT file and its WebVTT twin.
        SubtitleUrls = string.IsNullOrEmpty(subtitleUrl)
            ? Array.Empty<SubtitleUrlDto>()
            : new[]
            {
                new SubtitleUrlDto { Url = subtitleUrl, Type = SubtitleType.TTML },
                new SubtitleUrlDto { Url = Path.ChangeExtension(subtitleUrl, ".vtt"), Type = SubtitleType.WEBVTT },
            },
        ExternalIds = Array.Empty<ExternalId>()
    };

    private static ResultItemDto Bond(string subtitleUrl = "") => Item("bond", subtitleUrl, (Hd, 3), (Sd, 2), (Low, 1));

    private static ResultItemDto BondEnglish() => Item("bond-eng", string.Empty, (EngHd, 3), (EngLow, 1));

    private readonly Dictionary<string, List<DownloadHistoryEntry>> _history = new();

    private void Record(string itemId, string url, string path)
    {
        if (!_history.TryGetValue(itemId, out var entries))
        {
            entries = new List<DownloadHistoryEntry>();
            _history[itemId] = entries;
            _historyMock
                .Setup(h => h.GetAllByItemIdAndSubscriptionIdAsync(itemId, _subscription.Id))
                .ReturnsAsync(() => _history[itemId].ToList());
        }

        var entry = new DownloadHistoryEntry
        {
            Id = _history.Values.Sum(e => e.Count) + 1,
            ItemId = itemId,
            SubscriptionId = _subscription.Id,
            VideoUrl = url,
            DownloadPath = path,
            Title = "Bond",
            Language = "deu"
        };
        entries.Add(entry);
        _historyMock
            .Setup(h => h.GetLatestByDownloadPathAsync(path, _subscription.Id))
            .ReturnsAsync(entry);
    }

    private void AddEnglishTrack()
    {
        File.WriteAllText(_engPath, "low english");
        Record("bond-eng", EngLow, _engPath);
        SetProbe(_engPath, 0, _length);
    }

    private void SetProbe(string urlOrPath, int height, TimeSpan duration)
    {
        _ffmpegMock
            .Setup(f => f.GetMediaInfoAsync(urlOrPath, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LocalMediaInfo { FilePath = urlOrPath, Height = height, Duration = duration, FrameRate = 25 });
    }

    private Task<IReadOnlyList<DownloadJob>> Run(params ResultItemDto[] items) =>
        _service.BuildUpgradeJobsAsync(_subscription, items.Select(i => new KnownDownload(i, null)).ToList(), CancellationToken.None);

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldReplaceOnlyTheVideo_WhenTheLengthMatchesWithinOneFrame()
    {
        // Arrange: 0.03 s is less than one frame at 25 fps.
        SetProbe(Hd, 1080, _length + TimeSpan.FromSeconds(0.03));

        // Act
        var job = Assert.Single(await Run(Bond()));

        // Assert
        Assert.False(job.ReplaceAsBundle);
        var video = Assert.Single(job.DownloadItems);
        Assert.Equal(Hd, video.SourceUrl);
        Assert.Equal(_videoPath, video.ReplaceFilePath);
        Assert.Equal(_length, video.ExpectedDuration);
        Assert.Equal(TimeSpan.FromSeconds(0.04), video.DurationTolerance);
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldTryTheOtherZdfServer_WhenHdIsGoneFromOne()
    {
        // Arrange
        SetProbe(HdMirror, 1080, _length);

        // Act
        var job = Assert.Single(await Run(Bond()));

        // Assert
        Assert.Equal(HdMirror, Assert.Single(job.DownloadItems).SourceUrl);
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldTakeTheEnglishTrackAlong_WhenItExistsInBetterQualityAndSameLength()
    {
        // Arrange: the English version is a search result of its own, stored as "Bond.eng.mka".
        AddEnglishTrack();
        SetProbe(Hd, 1080, _length);
        SetProbe(EngHd, 1080, _length);

        // Act
        var jobs = await Run(Bond(), BondEnglish());

        // Assert: one job with both files; the English item is not upgraded a second time on its own.
        var job = Assert.Single(jobs);
        var track = Assert.Single(job.DownloadItems, i => i.JobType == DownloadType.AudioExtraction);
        Assert.Equal(EngHd, track.SourceUrl);
        Assert.Equal(_engPath, track.ReplaceFilePath);
        Assert.Equal("bond-eng", track.SourceItemId);
        Assert.Equal("eng", track.Language);
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldReplaceEverything_WhenTheLengthDiffers()
    {
        // Arrange: HD is 2 s longer. The English track exists in HD with the same 2 s; the old
        // subtitle file "Bond.deu.sdh.vtt" was written by the plugin but would no longer fit.
        AddEnglishTrack();
        var oldSubtitle = Path.Combine(_directory, "Bond.deu.sdh.vtt");
        File.WriteAllText(oldSubtitle, "WEBVTT");
        Record("bond", "https://utstreaming.zdf.de/old_hoh_deu_Bond.vtt", oldSubtitle);
        var newLength = _length + TimeSpan.FromSeconds(2);
        SetProbe(Hd, 1080, newLength);
        SetProbe(EngHd, 1080, newLength);

        // Act
        var job = Assert.Single(await Run(Bond("https://utstreaming.zdf.de/F1_hoh_deu_Bond.xml"), BondEnglish()));

        // Assert
        Assert.True(job.ReplaceAsBundle);
        Assert.All(job.DownloadItems, i => Assert.Null(i.ReplaceFilePath));
        Assert.Equal(Hd, Assert.Single(job.DownloadItems, i => i.JobType == DownloadType.FFmpegDownload).SourceUrl);
        Assert.Equal(EngHd, Assert.Single(job.DownloadItems, i => i.JobType == DownloadType.AudioExtraction).SourceUrl);
        var subtitles = job.DownloadItems.Where(i => i.JobType == DownloadType.SubtitleDownload).Select(i => Path.GetFileName(i.DestinationPath)).OrderBy(n => n, StringComparer.Ordinal);
        Assert.Equal(new[] { "Bond.deu.sdh.ttml", "Bond.deu.sdh.vtt" }, subtitles);
        Assert.Empty(job.FilesToRemove);
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldRemoveOldPluginSubtitles_TheSubscriptionNoLongerWants()
    {
        // Arrange: subtitles for the hard of hearing are switched off now.
        var oldSubtitle = Path.Combine(_directory, "Bond.deu.sdh.vtt");
        File.WriteAllText(oldSubtitle, "WEBVTT");
        Record("bond", "https://utstreaming.zdf.de/old_hoh_deu_Bond.vtt", oldSubtitle);
        var subscription = _subscription with { Accessibility = new AccessibilitySettings { DownloadHearingImpairedSubtitles = false } };
        SetProbe(Hd, 1080, _length + TimeSpan.FromSeconds(2));

        // Act
        var job = Assert.Single(await _service.BuildUpgradeJobsAsync(subscription, new[] { new KnownDownload(Bond("https://utstreaming.zdf.de/F1_hoh_deu_Bond.xml"), null) }, CancellationToken.None));

        // Assert
        Assert.True(job.ReplaceAsBundle);
        Assert.DoesNotContain(job.DownloadItems, i => i.JobType == DownloadType.SubtitleDownload);
        Assert.Equal(new[] { oldSubtitle }, job.FilesToRemove);
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldReplaceNothing_WhenTheLengthDiffersAndASubtitleFileIsNotThePlugins()
    {
        // Arrange
        File.WriteAllText(Path.Combine(_directory, "Bond.eng.srt"), "1\n00:00:01,000 --> 00:00:02,000\nhi\n");
        SetProbe(Hd, 1080, _length + TimeSpan.FromSeconds(2));

        // Act
        var jobs = await Run(Bond());

        // Assert
        Assert.Empty(jobs);
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldReplaceNothing_WhenTheLengthDiffersAndTheEnglishTrackIsNotAvailableInIt()
    {
        // Arrange: HD video is 2 s longer, the English HD track keeps the old length.
        AddEnglishTrack();
        SetProbe(Hd, 1080, _length + TimeSpan.FromSeconds(2));
        SetProbe(EngHd, 1080, _length);
        SetProbe(EngLow, 270, _length);

        // Act
        var jobs = await Run(Bond(), BondEnglish());

        // Assert: nothing - and the English track alone is not touched either (it fits the old video).
        Assert.DoesNotContain(jobs, j => j.ItemId == "bond");
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldReplaceNothing_WhenTheLengthDiffersAndTheVideoHoldsEmbeddedSubtitles()
    {
        // Arrange
        _oldVideoTracks = "0,video\n1,audio,deu\n2,subtitle,eng\n";
        SetProbe(Hd, 1080, _length + TimeSpan.FromSeconds(2));

        // Act
        var jobs = await Run(Bond());

        // Assert
        Assert.Empty(jobs);
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldNotUseAMuchShorterVersion()
    {
        // Arrange: five minutes missing - possibly incomplete.
        SetProbe(Hd, 1080, _length - TimeSpan.FromMinutes(5));

        // Act
        var jobs = await Run(Bond());

        // Assert
        Assert.Empty(jobs);
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldNotReplace_WhenTheBetterVersionIsNotSharper()
    {
        // Arrange
        SetProbe(Hd, 270, _length);

        // Act
        var jobs = await Run(Bond());

        // Assert
        Assert.Empty(jobs);
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldNotProbeAnything_WhenTheBestQualityIsAlreadyOnDisk()
    {
        // Arrange: the history holds the old and the upgraded URL.
        Record("bond", HdMirror, _videoPath);

        // Act
        var jobs = await Run(Bond());

        // Assert
        Assert.Empty(jobs);
        _ffmpegMock.Verify(f => f.GetMediaInfoAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldUpgradeTheEnglishTrackOnItsOwn_WhenTheVideoIsAlreadyBest()
    {
        // Arrange
        Record("bond", HdMirror, _videoPath);
        AddEnglishTrack();
        SetProbe(EngHd, 1080, _length);

        // Act
        var job = Assert.Single(await Run(Bond(), BondEnglish()));

        // Assert
        var track = Assert.Single(job.DownloadItems);
        Assert.Equal(DownloadType.AudioExtraction, track.JobType);
        Assert.Equal(EngHd, track.SourceUrl);
        Assert.Equal(_engPath, track.ReplaceFilePath);
    }

    private void SetAudioProbe(string urlOrPath, long audioBitRate)
    {
        _ffmpegMock
            .Setup(f => f.GetMediaInfoAsync(urlOrPath, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LocalMediaInfo { FilePath = urlOrPath, Height = 1080, Duration = _length, FrameRate = 25, AudioBitRate = audioBitRate });
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldNotUpgradeAnAudioTrackOfUnknownQuality_WhenTheBetterOneIsNotMeasurablyBetter()
    {
        // Arrange: the duplicate detection backfilled the history without a URL. The track on disk
        // (Matroska, measured a little high) is in fact the best version already.
        Record("bond", HdMirror, _videoPath);
        File.WriteAllText(_engPath, "english");
        Record("bond-eng", string.Empty, _engPath);
        SetAudioProbe(_engPath, 196_000);
        SetAudioProbe(EngHd, 192_000);

        // Act
        var jobs = await Run(Bond(), BondEnglish());

        // Assert
        Assert.Empty(jobs);
        _ffmpegMock.Verify(f => f.GetMediaInfoAsync(EngLow, It.IsAny<CancellationToken>()), Times.Never());
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldUpgradeAnAudioTrackOfUnknownQuality_WhenTheBetterOneHasAClearlyHigherBitRate()
    {
        // Arrange
        Record("bond", HdMirror, _videoPath);
        File.WriteAllText(_engPath, "english");
        Record("bond-eng", string.Empty, _engPath);
        SetAudioProbe(_engPath, 98_000);
        SetAudioProbe(EngHd, 192_000);

        // Act
        var job = Assert.Single(await Run(Bond(), BondEnglish()));

        // Assert
        var track = Assert.Single(job.DownloadItems);
        Assert.Equal(EngHd, track.SourceUrl);
        Assert.Equal(_engPath, track.ReplaceFilePath);
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldUpgradeAFileOnce_WhenTheFilmIsListedTwice()
    {
        // Arrange: the same film on two channels (same URLs, other id); the second listing was
        // skipped at download time, the history recorded it with the same file.
        Record("bond-neo", Low, _videoPath);
        SetProbe(Hd, 1080, _length);
        var neo = Item("bond-neo", string.Empty, (Hd, 3), (Sd, 2), (Low, 1));

        // Act
        var jobs = await Run(Bond(), neo);

        // Assert
        var job = Assert.Single(jobs);
        Assert.Equal(_videoPath, Assert.Single(job.DownloadItems).ReplaceFilePath);
        _ffmpegMock.Verify(f => f.GetMediaInfoAsync(Hd, It.IsAny<CancellationToken>()), Times.Once());
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldUpgradeAnAudioTrackOnce_WhenTheFilmIsListedTwice()
    {
        // Arrange
        Record("bond", HdMirror, _videoPath);
        AddEnglishTrack();
        Record("bond-eng-neo", EngLow, _engPath);
        SetProbe(EngHd, 1080, _length);
        var englishNeo = Item("bond-eng-neo", string.Empty, (EngHd, 3), (EngLow, 1));

        // Act
        var jobs = await Run(Bond(), BondEnglish(), englishNeo);

        // Assert
        var job = Assert.Single(jobs);
        Assert.Equal(_engPath, Assert.Single(job.DownloadItems).ReplaceFilePath);
        _ffmpegMock.Verify(f => f.GetMediaInfoAsync(EngHd, It.IsAny<CancellationToken>()), Times.Once());
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldNotQueueTheSameUpgradeTwice()
    {
        // Arrange: a second run while the first upgrade still waits in the queue.
        SetProbe(Hd, 1080, _length);

        // Act
        var first = await Run(Bond());
        var second = await Run(Bond());

        // Assert
        Assert.Single(first);
        Assert.Empty(second);
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldNotProbeAgain_AfterTheLengthDifferedAndSomethingWasMissing()
    {
        // Arrange
        _oldVideoTracks = "0,video\n1,audio,deu\n2,subtitle,eng\n";
        SetProbe(Hd, 1080, _length + TimeSpan.FromSeconds(2));

        // Act
        await Run(Bond());
        await Run(Bond());

        // Assert
        _ffmpegMock.Verify(f => f.GetMediaInfoAsync(Hd, It.IsAny<CancellationToken>()), Times.Once());
    }

    [Theory]
    [InlineData(false, QualitySelectionOrder.HighestToLowest, false)]
    [InlineData(true, QualitySelectionOrder.LowestToHighest, false)]
    [InlineData(true, QualitySelectionOrder.HighestToLowest, true)]
    public async Task BuildUpgradeJobsAsync_ShouldOnlyUpgrade_WhenSwitchedOnAndHighestQualityIsPreferred(bool upgradeQuality, QualitySelectionOrder order, bool expectJob)
    {
        // Arrange
        SetProbe(Hd, 1080, _length);
        var subscription = _subscription with { Download = new DownloadSettings { UpgradeQuality = upgradeQuality, SelectionOrder = order } };

        // Act
        var jobs = await _service.BuildUpgradeJobsAsync(subscription, new[] { new KnownDownload(Bond(), null) }, CancellationToken.None);

        // Assert
        Assert.Equal(expectJob, jobs.Count == 1);
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldUpgradeARepublishedItem_RecognizedByItsFile()
    {
        // Arrange: ZDF re-published the film ("/4/" instead of "/1/"), so MediathekView lists it under
        // new ids and URLs the history has never seen. The files on disk were recognized by path.
        AddEnglishTrack();
        const string NewHd = "https://nrodlzdf-a.akamaihd.net/de/zdf/26/12/film/4/film_a1a2_6660k_p37v17.mp4";
        const string NewLow = "https://rodlzdf-a.akamaihd.net/de/zdf/26/12/film/4/film_a1a2_808k_p11v17.mp4";
        const string NewEngHd = "https://nrodlzdf-a.akamaihd.net/de/zdf/26/12/film/4/film_a3a4_6660k_p37v17.mp4";
        var republished = Item("1348395", string.Empty, (NewHd, 3), (NewLow, 1));
        var republishedEnglish = Item("1348474", string.Empty, (NewEngHd, 3));
        SetProbe(NewHd, 1080, _length);
        SetProbe(NewEngHd, 1080, _length);

        // Act
        var jobs = await _service.BuildUpgradeJobsAsync(
            _subscription,
            new[] { new KnownDownload(republished, _videoPath), new KnownDownload(republishedEnglish, _engPath) },
            CancellationToken.None);

        // Assert: the measured 270p decides; the English track is found through its file as well.
        var job = Assert.Single(jobs);
        Assert.Equal(NewHd, Assert.Single(job.DownloadItems, i => i.JobType == DownloadType.FFmpegDownload).SourceUrl);
        var track = Assert.Single(job.DownloadItems, i => i.JobType == DownloadType.AudioExtraction);
        Assert.Equal(NewEngHd, track.SourceUrl);
        Assert.Equal("1348474", track.SourceItemId);
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldNotReplaceARepublishedItem_WhenTheFileIsAlreadyAsSharp()
    {
        // Arrange: unknown quality on disk, and the measured file is already 1080p.
        SetProbe(_videoPath, 1080, _length);
        const string NewHd = "https://nrodlzdf-a.akamaihd.net/de/zdf/26/12/film/4/film_a1a2_6660k_p37v17.mp4";
        SetProbe(NewHd, 1080, _length);
        var republished = Item("1348395", string.Empty, (NewHd, 3));

        // Act
        var jobs = await _service.BuildUpgradeJobsAsync(_subscription, new[] { new KnownDownload(republished, _videoPath) }, CancellationToken.None);

        // Assert
        Assert.Empty(jobs);
    }

    [Fact]
    public void Companions_ShouldListTheTracksAndSubtitlesNamedAfterTheVideo()
    {
        // Arrange
        foreach (var name in new[] { "Bond.eng.mka", "Bond [AD].deu.mka", "Bond.deu.sdh.vtt", "Bond.nfo", "Bond 2.mkv", "Bond 2.deu.vtt", "Other.eng.mka" })
        {
            File.WriteAllText(Path.Combine(_directory, name), "x");
        }

        // Act
        var companions = QualityUpgradeService.Companions(_videoPath).Select(Path.GetFileName);

        // Assert
        Assert.Equal(new[] { "Bond [AD].deu.mka", "Bond.deu.sdh.vtt", "Bond.eng.mka" }, companions);
    }
}
