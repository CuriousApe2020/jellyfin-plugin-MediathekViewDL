using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class EpisodeMetadataEnricherTests
{
    private readonly Mock<ITmdbEpisodeLookup> _tmdbMock;
    private readonly PluginConfiguration _configuration;
    private readonly EpisodeMetadataEnricher _enricher;

    public EpisodeMetadataEnricherTests()
    {
        _tmdbMock = new Mock<ITmdbEpisodeLookup>();
        _configuration = new PluginConfiguration();
        _configuration.Network.TmdbApiKey = "key";
        var configProvider = new Mock<IConfigurationProvider>();
        configProvider.SetupGet(p => p.ConfigurationOrNull).Returns(_configuration);
        _enricher = new EpisodeMetadataEnricher(_tmdbMock.Object, configProvider.Object, Mock.Of<ILogger<EpisodeMetadataEnricher>>());
    }

    private static NfoDTO CreateNfo(string description) => new()
    {
        FilePath = Path.Combine(Path.GetTempPath(), $"S2025E088_{Guid.NewGuid():N}.nfo"),
        Title = "Bares für Rares vom 13. Januar 2025",
        Description = description,
        Season = 2025,
        Episode = 88,
        AirDate = new DateTime(2025, 1, 13, 14, 5, 0, DateTimeKind.Utc),
        TmdbSeriesId = "42"
    };

    private void SetupEpisode(string overview, string stillPath)
    {
        _tmdbMock
            .Setup(t => t.FindEpisodeByAirDateAsync(42, "key", new DateOnly(2025, 1, 13), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TmdbEpisode(16, 1, "Folge 1", overview, stillPath, new DateOnly(2025, 1, 13)));
    }

    [Fact]
    public async Task EnrichAsync_ShouldKeepMediathekDescription_WhenPresent()
    {
        // Arrange
        SetupEpisode("TMDB-Text", string.Empty);
        var nfo = CreateNfo("ZDF-Text");

        // Act
        await _enricher.EnrichAsync(nfo, CancellationToken.None);

        // Assert
        Assert.Equal("ZDF-Text", nfo.Description);
    }

    [Fact]
    public async Task EnrichAsync_ShouldUseTmdbDescription_WhenMediathekHasNone()
    {
        // Arrange
        SetupEpisode("TMDB-Text", string.Empty);
        var nfo = CreateNfo(string.Empty);

        // Act
        await _enricher.EnrichAsync(nfo, CancellationToken.None);

        // Assert
        Assert.Equal("TMDB-Text", nfo.Description);
    }

    [Fact]
    public async Task EnrichAsync_ShouldKeepLibrarySeasonAndEpisodeNumbers()
    {
        // Arrange
        SetupEpisode("TMDB-Text", string.Empty);
        var nfo = CreateNfo(string.Empty);

        // Act
        await _enricher.EnrichAsync(nfo, CancellationToken.None);

        // Assert
        Assert.Equal(2025, nfo.Season);
        Assert.Equal(88, nfo.Episode);
    }

    [Fact]
    public async Task EnrichAsync_ShouldDownloadStillNextToVideo()
    {
        // Arrange
        SetupEpisode(string.Empty, "/still.jpg");
        var nfo = CreateNfo("ZDF-Text");
        var expectedThumb = Path.ChangeExtension(nfo.FilePath, null) + "-thumb.jpg";

        // Act
        await _enricher.EnrichAsync(nfo, CancellationToken.None);

        // Assert
        _tmdbMock.Verify(t => t.DownloadStillAsync("/still.jpg", expectedThumb, It.IsAny<CancellationToken>()), Times.Once());
    }

    [Fact]
    public async Task EnrichAsync_ShouldDoNothing_WhenNoSeriesIdIsSet()
    {
        // Arrange
        var nfo = CreateNfo(string.Empty);
        nfo.TmdbSeriesId = null;

        // Act
        await _enricher.EnrichAsync(nfo, CancellationToken.None);

        // Assert
        _tmdbMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task EnrichAsync_ShouldDoNothing_WhenNoApiKeyIsConfigured()
    {
        // Arrange
        _configuration.Network.TmdbApiKey = string.Empty;
        var nfo = CreateNfo(string.Empty);

        // Act
        await _enricher.EnrichAsync(nfo, CancellationToken.None);

        // Assert
        _tmdbMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task EnrichAsync_ShouldSwallowLookupErrors()
    {
        // Arrange
        _tmdbMock
            .Setup(t => t.FindEpisodeByAirDateAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<DateOnly>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("boom"));
        var nfo = CreateNfo("ZDF-Text");

        // Act
        var exception = await Record.ExceptionAsync(() => _enricher.EnrichAsync(nfo, CancellationToken.None));

        // Assert
        Assert.Null(exception);
        Assert.Equal("ZDF-Text", nfo.Description);
    }

    [Theory]
    [InlineData(2025, 1, 13, 22, 30, 2025, 1, 13)] // 23:30 CET is still the 13th
    [InlineData(2025, 1, 13, 23, 30, 2025, 1, 14)] // 00:30 CET is already the 14th
    [InlineData(2025, 7, 13, 22, 30, 2025, 7, 14)] // 00:30 CEST (summer time)
    public void ToGermanDate_ShouldConvertUtcToGermanCalendarDay(int y, int mo, int d, int h, int mi, int ey, int em, int ed)
    {
        // Arrange
        var utc = new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Utc);

        // Act
        var result = EpisodeMetadataEnricher.ToGermanDate(utc);

        // Assert
        Assert.Equal(new DateOnly(ey, em, ed), result);
    }
}
