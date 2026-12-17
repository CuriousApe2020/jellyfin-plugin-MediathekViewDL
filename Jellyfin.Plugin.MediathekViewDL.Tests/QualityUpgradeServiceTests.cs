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
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Sync;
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
    private Subscription _subscription;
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
            .ReturnsAsync((IEnumerable<string> args, CancellationToken _, bool _, IProgress<double>? _) =>
                (0, args.Contains("json") ? TracksAsJson(_oldVideoTracks) : _oldVideoTracks, string.Empty));
        _hlsReaderMock
            .Setup(r => r.GetSubtitleTracksAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<HlsSubtitleTrack>());
        _ardReaderMock
            .Setup(r => r.GetSubtitleTracksAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<ArdSubtitleTrack>());

        // What was downloaded on 3 December: the 808k video, after HD and SD answered 404.
        Record("bond", Low, _videoPath);
        SetProbe(_videoPath, 270, _length);

        var subtitleUrls = new Mock<IUrlValidationService>();
        subtitleUrls.Setup(x => x.ValidateUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var subtitles = new SubtitleJobBuilder(_hlsReaderMock.Object, _ardReaderMock.Object, subtitleUrls.Object, Mock.Of<ILogger<SubtitleJobBuilder>>());
        _service = new QualityUpgradeService(_historyMock.Object, _selectorMock.Object, _ffmpegMock.Object, subtitles, _rejections, Mock.Of<ILogger<QualityUpgradeService>>());
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    /// <summary>
    /// The tracks in ffprobe's JSON form, from lines of "index,type[,language[,source[,ad]]]".
    /// </summary>
    private static string TracksAsJson(string tracks)
    {
        var streams = tracks.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line =>
        {
            var parts = line.Split(',');
            var tags = new Dictionary<string, string>();
            if (parts.Length > 2)
            {
                tags["language"] = parts[2];
            }

            if (parts.Length > 3)
            {
                tags["MVDL_SOURCE"] = parts[3];
            }

            return new Dictionary<string, object>
            {
                ["index"] = int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture),
                ["codec_type"] = parts[1],
                ["disposition"] = new Dictionary<string, int> { ["visual_impaired"] = parts.Length > 4 ? 1 : 0 },
                ["tags"] = tags,
            };
        });
        return System.Text.Json.JsonSerializer.Serialize(new { streams });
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
        _historyMock
            .Setup(h => h.GetBySubscriptionIdAsync(_subscription.Id))
            .ReturnsAsync(() => _history.Values.SelectMany(e => e).ToList());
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

    [Theory]
    [InlineData("/m/Film/Film.eng.mka", "/m/Film/Film.eng.mkv", true)] // English twice
    [InlineData("/m/Film/Film.eng.mka", "/m/Film/Film.mkv", false)] // English for the German video
    [InlineData("/m/Film/Film.deu.mka", "/m/Film/Film.mkv", false)] // German beside German: AD or plain language
    [InlineData("/m/Film/Film [AD].eng.mka", "/m/Film/Film.eng.mkv", false)] // audio description
    [InlineData("/m/Film/Film.und.mka", "/m/Film/Film.und.mkv", false)] // language unknown
    public void IsVideosOwnLanguage_ShouldOnlyFlagAForeignTrackRepeatingTheVideosLanguage(string track, string video, bool expected)
    {
        // Arrange
        // (theory data)

        // Act
        var result = QualityUpgradeService.IsVideosOwnLanguage(track, video);

        // Assert
        Assert.Equal(expected, result);
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldReplaceOnlyTheVideo_WhenTheLengthMatchesWithinOneFrame()
    {
        // Arrange: 0.03 s is less than one frame at 25 fps.
        SetProbe(Hd, 1080, _length + TimeSpan.FromSeconds(0.03));

        // Act
        var job = Assert.Single(await Run(Bond()));

        // Assert
        Assert.Null(job.VersionUpgrade);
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

    private string NewVersion => Path.Combine(_directory, "Bond - 1080p.mkv");

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldDownloadANewVersionThatReplacesTheOld_WhenTheLengthDiffers()
    {
        // Arrange: HD is 2 s longer. The English track and the old subtitle file
        // "Bond.deu.sdh.vtt" were written by the plugin.
        AddEnglishTrack();
        var oldSubtitle = Path.Combine(_directory, "Bond.deu.sdh.vtt");
        File.WriteAllText(oldSubtitle, "WEBVTT");
        Record("bond", "https://utstreaming.zdf.de/old_hoh_deu_Bond.vtt", oldSubtitle);
        SetProbe(Hd, 1080, _length + TimeSpan.FromSeconds(2));

        // Act
        var job = Assert.Single(await Run(Bond("https://utstreaming.zdf.de/F1_hoh_deu_Bond.xml"), BondEnglish()));

        // Assert: everything goes next to the old files as "Bond - 1080p.*"; the English track is
        // fetched in its best version and synchronised to the new video when downloaded.
        var plan = Assert.IsType<VersionUpgrade>(job.VersionUpgrade);
        Assert.True(plan.ReplaceOld);
        Assert.Equal(_videoPath, plan.OldVideoPath);
        Assert.Equal(NewVersion, plan.NewVideoPath);
        Assert.Equal("270p", plan.OldLabel);
        Assert.Equal(new[] { _videoPath, _engPath, oldSubtitle }.Order(), plan.OldFiles.Order());
        Assert.All(job.DownloadItems, i => Assert.Null(i.ReplaceFilePath));
        var video = Assert.Single(job.DownloadItems, i => i.JobType == DownloadType.FFmpegDownload);
        Assert.Equal((Hd, NewVersion), (video.SourceUrl, video.DestinationPath));
        var track = Assert.Single(job.DownloadItems, i => i.JobType == DownloadType.AudioExtraction);
        Assert.Equal((EngHd, Path.Combine(_directory, "Bond - 1080p.eng.mka"), "bond-eng", "eng"), (track.SourceUrl, track.DestinationPath, track.SourceItemId, track.Language));
        var subtitles = job.DownloadItems.Where(i => i.JobType == DownloadType.SubtitleDownload).Select(i => Path.GetFileName(i.DestinationPath)).Order(StringComparer.Ordinal);
        Assert.Equal(new[] { "Bond - 1080p.deu.sdh.vtt" }, subtitles);
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldDropOldPluginSubtitles_TheSubscriptionNoLongerWants()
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
        Assert.True(job.VersionUpgrade!.ReplaceOld);
        Assert.DoesNotContain(job.DownloadItems, i => i.JobType == DownloadType.SubtitleDownload);
        Assert.Contains(oldSubtitle, job.VersionUpgrade.OldFiles);
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldKeepBothVersions_WhenASubtitleFileIsNotThePlugins()
    {
        // Arrange
        File.WriteAllText(Path.Combine(_directory, "Bond.eng.srt"), "1\n00:00:01,000 --> 00:00:02,000\nhi\n");
        SetProbe(Hd, 1080, _length + TimeSpan.FromSeconds(2));

        // Act
        var job = Assert.Single(await Run(Bond()));

        // Assert
        Assert.False(job.VersionUpgrade!.ReplaceOld);
        Assert.Contains("Bond.eng.srt", job.VersionUpgrade.KeptBecause, StringComparison.Ordinal);
        Assert.DoesNotContain(Path.Combine(_directory, "Bond.eng.srt"), job.VersionUpgrade.OldFiles);
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldBringTheEnglishTrackAlong_EvenWhenItsLengthDiffersFromTheNewVideo()
    {
        // Arrange: HD video is 2 s longer, the English HD track keeps the old length - it is measured
        // against the new video when downloaded and moved to fit.
        AddEnglishTrack();
        SetProbe(Hd, 1080, _length + TimeSpan.FromSeconds(2));
        SetProbe(EngHd, 1080, _length);

        // Act
        var job = Assert.Single(await Run(Bond(), BondEnglish()), j => j.ItemId == "bond");

        // Assert
        Assert.True(job.VersionUpgrade!.ReplaceOld);
        Assert.Equal(EngHd, Assert.Single(job.DownloadItems, i => i.JobType == DownloadType.AudioExtraction).SourceUrl);
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldKeepBothVersions_WhenTheEnglishVersionIsNoLongerOffered()
    {
        // Arrange
        AddEnglishTrack();
        SetProbe(Hd, 1080, _length + TimeSpan.FromSeconds(2));

        // Act: only the German item is in this run's results.
        var job = Assert.Single(await Run(Bond()));

        // Assert: the new version comes without English, so the old one stays next to it.
        Assert.False(job.VersionUpgrade!.ReplaceOld);
        Assert.Contains("Bond.eng.mka", job.VersionUpgrade.KeptBecause, StringComparison.Ordinal);
        Assert.DoesNotContain(job.DownloadItems, i => i.JobType == DownloadType.AudioExtraction);
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldBuildTheEmbeddedEnglishTrackIntoTheNewVersion()
    {
        // Arrange: the English audio was built into the video by the plugin (tagged with its source).
        _oldVideoTracks = $"0,video\n1,audio,deu\n2,audio,eng,{EngLow}\n";
        Record("bond-eng", EngLow, EmbeddedAudioTrack.HistoryPath(_videoPath, "eng"));
        SetProbe(Hd, 1080, _length + TimeSpan.FromSeconds(2));

        // Act
        var job = Assert.Single(await Run(Bond(), BondEnglish()), j => j.ItemId == "bond");

        // Assert
        Assert.True(job.VersionUpgrade!.ReplaceOld);
        var track = Assert.Single(job.DownloadItems, i => i.JobType == DownloadType.AudioExtraction);
        Assert.Equal((EngHd, "eng", "bond-eng"), (track.SourceUrl, track.Language, track.SourceItemId));
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldKeepBothVersions_WhenTheVideoHoldsTracksOfSomeoneElse()
    {
        // Arrange: an English subtitle and a French track built in by someone else.
        _oldVideoTracks = "0,video\n1,audio,deu\n2,audio,fra\n3,subtitle,eng\n";
        SetProbe(Hd, 1080, _length + TimeSpan.FromSeconds(2));

        // Act
        var job = Assert.Single(await Run(Bond()));

        // Assert
        Assert.False(job.VersionUpgrade!.ReplaceOld);
        Assert.Contains("subtitle (eng)", job.VersionUpgrade.KeptBecause, StringComparison.Ordinal);
        Assert.Contains("audio (fra)", job.VersionUpgrade.KeptBecause, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldCarryALanguageVersionAlong()
    {
        // Arrange: the English version was cut differently and kept as "Bond - Englisch.mkv".
        var englishVersion = Path.Combine(_directory, "Bond - Englisch.mkv");
        File.WriteAllText(englishVersion, "english video");
        Record("bond-eng", EngLow, englishVersion);
        SetProbe(Hd, 1080, _length + TimeSpan.FromSeconds(2));

        // Act
        var job = Assert.Single(await Run(Bond(), BondEnglish()), j => j.ItemId == "bond");

        // Assert
        Assert.True(job.VersionUpgrade!.ReplaceOld);
        Assert.Contains(englishVersion, job.VersionUpgrade.OldFiles);
        var track = Assert.Single(job.DownloadItems, i => i.JobType == DownloadType.AudioExtraction);
        Assert.Equal((EngHd, "eng"), (track.SourceUrl, track.Language));
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldReplaceTheOld_WhenAnUnrecordedSubtitleComesWithTheNewVersion()
    {
        // Arrange: "Bond.deu.sdh.vtt" predates the history (as "Sag niemals nie.deu.ttml" did); the new
        // version brings German subtitles for the hard of hearing itself.
        File.WriteAllText(Path.Combine(_directory, "Bond.deu.sdh.vtt"), "WEBVTT");
        SetProbe(Hd, 1080, _length + TimeSpan.FromSeconds(2));

        // Act
        var job = Assert.Single(await Run(Bond("https://utstreaming.zdf.de/F1_hoh_deu_Bond.xml")));

        // Assert
        Assert.True(job.VersionUpgrade!.ReplaceOld);
        Assert.Contains(Path.Combine(_directory, "Bond.deu.sdh.vtt"), job.VersionUpgrade.OldFiles);
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldReplaceTheOld_WhenTheNewVersionBringsAnySubtitleInThatLanguage()
    {
        // Arrange: a plain German subtitle from before the history; the new version brings German
        // subtitles for the hard of hearing.
        File.WriteAllText(Path.Combine(_directory, "Bond.deu.vtt"), "WEBVTT");
        SetProbe(Hd, 1080, _length + TimeSpan.FromSeconds(2));

        // Act
        var job = Assert.Single(await Run(Bond("https://utstreaming.zdf.de/F1_hoh_deu_Bond.xml")));

        // Assert
        Assert.True(job.VersionUpgrade!.ReplaceOld);
        Assert.Contains(Path.Combine(_directory, "Bond.deu.vtt"), job.VersionUpgrade.OldFiles);
    }

    [Theory]
    [InlineData("Bond.srt")]
    [InlineData("Bond.deu.forced.vtt")]
    public async Task BuildUpgradeJobsAsync_ShouldKeepBoth_WhenAnOldSubtitleIsNotCovered(string subtitle)
    {
        // Arrange: no language named, or forced subtitles - nothing in the new version stands in for them.
        File.WriteAllText(Path.Combine(_directory, subtitle), "subtitle");
        SetProbe(Hd, 1080, _length + TimeSpan.FromSeconds(2));

        // Act
        var job = Assert.Single(await Run(Bond("https://utstreaming.zdf.de/F1_hoh_deu_Bond.xml")));

        // Assert
        Assert.False(job.VersionUpgrade!.ReplaceOld);
        Assert.DoesNotContain(Path.Combine(_directory, subtitle), job.VersionUpgrade.OldFiles);
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldReplaceTheOldAndDropItsSubtitle_WhenTheSubscriptionAllowsIt()
    {
        // Arrange
        _subscription = new Subscription { Id = _subscription.Id, Name = "Filme", Download = new DownloadSettings { UpgradeQuality = true, ReplaceDespiteLostSubtitles = true } };
        File.WriteAllText(Path.Combine(_directory, "Bond.srt"), "subtitle");
        SetProbe(Hd, 1080, _length + TimeSpan.FromSeconds(2));

        // Act
        var job = Assert.Single(await Run(Bond("https://utstreaming.zdf.de/F1_hoh_deu_Bond.xml")));

        // Assert: replaced; the subtitle goes with the old version instead of ending up next to the new one.
        Assert.True(job.VersionUpgrade!.ReplaceOld);
        Assert.Contains(Path.Combine(_directory, "Bond.srt"), job.VersionUpgrade.OldFiles);
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldNotQueueTheNewVersionAgain_WhenItExistsAlready()
    {
        // Arrange: an earlier upgrade kept both versions.
        File.WriteAllText(NewVersion, "1080p");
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
    public async Task BuildUpgradeJobsAsync_ShouldStopProbing_OnceTheBestReachableVersionIsNotSharper()
    {
        // Arrange: the best offered file is no sharper than the one on disk.
        SetProbe(Hd, 270, _length);
        SetProbe(Sd, 270, _length);

        // Act
        var jobs = await Run(Bond());

        // Assert: its mirror and the lower qualities are not asked for.
        Assert.Empty(jobs);
        _ffmpegMock.Verify(f => f.GetMediaInfoAsync(Hd, It.IsAny<CancellationToken>()), Times.Once());
        _ffmpegMock.Verify(f => f.GetMediaInfoAsync(HdMirror, It.IsAny<CancellationToken>()), Times.Never());
        _ffmpegMock.Verify(f => f.GetMediaInfoAsync(Sd, It.IsAny<CancellationToken>()), Times.Never());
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

        // Assert: no upgrade - only the check whether the track is in sync with its video.
        Assert.DoesNotContain(jobs, j => j.DownloadItems.Any(i => i.JobType == DownloadType.AudioExtraction));
        Assert.All(jobs, j => Assert.Equal(DownloadType.AudioResync, Assert.Single(j.DownloadItems).JobType));
        _ffmpegMock.Verify(f => f.GetMediaInfoAsync(EngLow, It.IsAny<CancellationToken>()), Times.Never());
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldMergeTheEnglishVersionIntoTheGermanOne_WhenBothAreOnDisk()
    {
        // Arrange: "Bond.mkv" and "Bond.eng.mkv" side by side - Jellyfin shows two versions.
        Record("bond", HdMirror, _videoPath);
        var english = Path.Combine(_directory, "Bond.eng.mkv");
        File.WriteAllText(english, "english");
        Record("bond-eng", EngHd, english);

        // Act
        var jobs = await Run(Bond());

        // Assert: one job, its English audio taken from the file on disk into the German video.
        var job = Assert.Single(jobs, j => j.ReplacementTarget is not null);
        Assert.Equal((_videoPath, english), (job.ReplacementTarget, job.ReplacesForeignVideo));
        Assert.StartsWith("Tonspur-Abgleich: ", job.Title, StringComparison.Ordinal);
        var item = Assert.Single(job.DownloadItems);
        Assert.Equal(DownloadType.AudioExtraction, item.JobType);
        Assert.Equal((english, Path.Combine(_directory, "Bond.eng.mka"), "eng"), (item.SourceUrl, item.DestinationPath, item.Language));
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldNotCheckATrack_ThatRepeatsTheLanguageOfTheOnlyVideo()
    {
        // Arrange: only the English video, and an English track file beside it ("How To Have Sex").
        File.Delete(_videoPath);
        var englishVideo = Path.Combine(_directory, "Bond.eng.mkv");
        var englishTrack = Path.Combine(_directory, "Bond.eng.mka");
        File.WriteAllText(englishVideo, "english video");
        File.WriteAllText(englishTrack, "english audio");
        Record("bond-eng", string.Empty, englishVideo);
        Record("bond-eng-track", string.Empty, englishTrack);

        // Act
        var jobs = await Run();

        // Assert: built in, the video would hold English twice.
        Assert.DoesNotContain(jobs, j => j.DownloadItems.Any(i => i.JobType == DownloadType.AudioResync));
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldQueueASyncCheck_ForAnAudioTrackFileNextToTheVideo()
    {
        // Arrange: the video is already best; the English track was stored next to it unchecked.
        Record("bond", HdMirror, _videoPath);
        AddEnglishTrack();

        // Act
        var job = Assert.Single(await Run(Bond(), BondEnglish()));

        // Assert: measured against what the track came from; the best English version is at hand
        // should it turn out to be cut differently.
        Assert.Equal("bond-eng", job.ItemId);
        Assert.Equal("Tonspur-Abgleich: Bond", job.Title);
        Assert.Equal("Bond", job.ItemInfo.Title);
        var item = Assert.Single(job.DownloadItems);
        Assert.Equal(DownloadType.AudioResync, item.JobType);
        Assert.Equal((EngLow, _engPath, _engPath, "eng"), (item.SourceUrl, item.DestinationPath, item.ReplaceFilePath, item.Language));
        Assert.Equal(EngHd, item.FallbackSourceUrls![0]);
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldNotQueueTheSyncCheckAgain_WhileItWaits()
    {
        // Arrange
        Record("bond", HdMirror, _videoPath);
        AddEnglishTrack();

        // Act
        var first = await Run(Bond(), BondEnglish());
        var second = await Run(Bond(), BondEnglish());

        // Assert
        Assert.Single(first);
        Assert.Empty(second);
    }

    [Fact]
    public async Task BuildUpgradeJobsAsync_ShouldQueueASyncCheckBySoundAlone_WhenTheLanguageVersionIsNoLongerOffered()
    {
        // Arrange
        Record("bond", HdMirror, _videoPath);
        AddEnglishTrack();

        // Act: the English item is not among this run's results.
        var job = Assert.Single(await Run(Bond()));

        // Assert: the sound decides - the recorded address is usually gone with the programme.
        var item = Assert.Single(job.DownloadItems);
        Assert.Equal(DownloadType.AudioResync, item.JobType);
        Assert.Equal(string.Empty, item.SourceUrl);
        Assert.Empty(item.FallbackSourceUrls!);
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
    public async Task BuildUpgradeJobsAsync_ShouldNotProbeAgain_WhileTheNewVersionWaitsInTheQueue()
    {
        // Arrange: a second run while the new version (kept beside the old one) is still queued.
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
