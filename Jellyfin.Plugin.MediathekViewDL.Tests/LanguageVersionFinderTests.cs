using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Providers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Sync;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using MediathekView.Api.External;
using MediathekView.Api.Models;
using MediathekView.Api.Models.ResourceItem;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public sealed class LanguageVersionFinderTests : IDisposable
{
    private const string GermanId = "eternal-de";
    private const string EnglishId = "eternal-en";
    private const string EnglishUrl = "https://zdf.de/eternal_en_6660k.mp4";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"langfind_{Guid.NewGuid():N}");
    private readonly string _video;
    private readonly Mock<IDownloadHistoryRepository> _historyMock = new();
    private readonly Mock<IMediathekMetadataResolver> _resolverMock = new();
    private readonly Mock<IMediathekViewApiClient> _apiMock = new();
    private readonly Mock<IVideoQualitySelector> _selectorMock = new();
    private readonly List<DownloadHistoryEntry> _history = new();
    private readonly LanguageVersionFinder _finder;
    private readonly VideoParser _parser = new(new Mock<ILogger<VideoParser>>().Object, new LanguageDetectionService());

    public LanguageVersionFinderTests()
    {
        Directory.CreateDirectory(_directory);
        _video = Path.Combine(_directory, "Eternal.mkv");
        File.WriteAllText(_video, "german");
        _history.Add(new DownloadHistoryEntry { Id = 1, ItemId = GermanId, DownloadPath = _video, Title = "Eternal" });
        _historyMock.Setup(h => h.GetBySubscriptionIdAsync(It.IsAny<Guid>())).ReturnsAsync(() => _history.ToList());
        _resolverMock
            .Setup(r => r.ResolveItemAsync(It.Is<MediathekItemLookup>(l => l.Path == _video), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MediathekItemMetadata { Id = GermanId, Name = "Eternal", OriginalTitle = "Eternal", Topic = "Spielfilm", Channel = "ZDF", Duration = TimeSpan.FromMinutes(100) });
        _selectorMock
            .Setup(s => s.GetOrderedCandidatesAsync(It.IsAny<IReadOnlyList<VideoUrlDto>>(), It.IsAny<BaseDownloadSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<VideoUrlDto> urls, BaseDownloadSettings _, CancellationToken _) => urls);
        _finder = new LanguageVersionFinder(
            _historyMock.Object,
            _resolverMock.Object,
            _apiMock.Object,
            _parser,
            _selectorMock.Object,
            new QualityUpgradeRejections(TimeProvider.System),
            Mock.Of<ILogger<LanguageVersionFinder>>());
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    private static Subscription Subscription(bool search = true) =>
        new() { Id = Guid.NewGuid(), Name = "Spielfilm", Download = new DownloadSettings { SearchLanguageVersions = search } };

    private void SetResults(params ResultItemDto[] items) =>
        _apiMock
            .Setup(a => a.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QueryResultDto { Results = new Collection<ResultItemDto>(items), QueryInfo = new QueryInfoDto { TotalResults = items.Length } });

    private static ResultItemDto Result(string id, string title, TimeSpan duration, string url = EnglishUrl) => new()
    {
        Id = id,
        Title = title,
        Topic = "Spielfilm",
        Channel = "ZDF",
        Description = string.Empty,
        Duration = duration,
        VideoUrls = new List<VideoUrlDto> { new() { Url = url, Quality = 3 } },
        SubtitleUrls = new List<SubtitleUrlDto>(),
        ExternalIds = new List<ExternalId>()
    };

    [Fact]
    public async Task FindAsync_ShouldQueueTheEnglishVersion_ForAGermanVideo()
    {
        // Arrange: the German "Eternal" and, in the Mediathek, "Eternal (Englisch)" and its trailer.
        SetResults(
            Result(GermanId, "Eternal", TimeSpan.FromMinutes(100), "https://zdf.de/eternal_de.mp4"),
            Result(EnglishId, "Eternal (Englisch)", TimeSpan.FromMinutes(101)),
            Result("trailer", "Eternal (Englisch) - Trailer", TimeSpan.FromMinutes(2), "https://zdf.de/trailer.mp4"));

        // Act
        var job = Assert.Single(await _finder.FindAsync(Subscription(), new HashSet<string>(), CancellationToken.None));

        // Assert: one audio track, built into the German video when downloaded.
        Assert.True(job.IsLanguageVersionLookup);
        var item = Assert.Single(job.DownloadItems);
        Assert.Equal(DownloadType.AudioExtraction, item.JobType);
        Assert.Equal((EnglishUrl, Path.Combine(_directory, "Eternal.eng.mka"), "eng", EnglishId), (item.SourceUrl, item.DestinationPath, item.Language, item.SourceItemId));
    }

    [Fact]
    public async Task FindAsync_ShouldQueueNothing_WhenTheLanguageIsAlreadyBuiltIn()
    {
        // Arrange
        _history.Add(new DownloadHistoryEntry { Id = 2, ItemId = "older-en", DownloadPath = EmbeddedAudioTrack.HistoryPath(_video, "eng") });
        SetResults(Result(EnglishId, "Eternal (Englisch)", TimeSpan.FromMinutes(101)));

        // Act
        var jobs = await _finder.FindAsync(Subscription(), new HashSet<string>(), CancellationToken.None);

        // Assert
        Assert.Empty(jobs);
    }

    [Fact]
    public async Task FindAsync_ShouldLookUpEachVideoOnlyOnceAWeek()
    {
        // Arrange
        SetResults();
        var subscription = Subscription();

        // Act
        await _finder.FindAsync(subscription, new HashSet<string>(), CancellationToken.None);
        await _finder.FindAsync(subscription, new HashSet<string>(), CancellationToken.None);

        // Assert
        _resolverMock.Verify(r => r.ResolveItemAsync(It.IsAny<MediathekItemLookup>(), It.IsAny<CancellationToken>()), Times.Once());
    }

    [Fact]
    public async Task FindAsync_ShouldDoNothing_WhenTheSubscriptionDoesNotAskForIt()
    {
        // Act
        var jobs = await _finder.FindAsync(Subscription(search: false), new HashSet<string>(), CancellationToken.None);

        // Assert
        Assert.Empty(jobs);
        _historyMock.Verify(h => h.GetBySubscriptionIdAsync(It.IsAny<Guid>()), Times.Never());
    }

    [Theory]
    [InlineData("Eternal (Englisch)", 101, true)]
    [InlineData("Eternal (Englisch)", 60, false)]
    [InlineData("Eternal (Audiodeskription)", 100, false)]
    [InlineData("Eternal", 100, false)]
    [InlineData("Ein ganz anderer Film (Englisch)", 100, false)]
    public void IsLanguageVersionOf_ShouldAcceptOnlyTheSameProgrammeInAnotherLanguage(string title, int minutes, bool expected)
    {
        // Arrange
        var german = _parser.ParseVideoInfo("Spielfilm", "Eternal", "ZDF")!;
        var candidate = _parser.ParseVideoInfo("Spielfilm", title, "ZDF")!;

        // Act
        var result = LanguageVersionFinder.IsLanguageVersionOf(german, TimeSpan.FromMinutes(100), candidate, TimeSpan.FromMinutes(minutes));

        // Assert
        Assert.Equal(expected, result);
    }
}
