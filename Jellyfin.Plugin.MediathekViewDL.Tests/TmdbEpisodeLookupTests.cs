using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.Protected;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class TmdbEpisodeLookupTests
{
    private const string SeriesJson = """
        {"seasons":[
          {"season_number":0,"air_date":"2013-06-01"},
          {"season_number":15,"air_date":"2024-01-08"},
          {"season_number":16,"air_date":"2025-01-13"}
        ]}
        """;

    private const string Season16Json = """
        {"episodes":[
          {"episode_number":1,"name":"Folge 1","overview":"Eine Taschenuhr.","still_path":"/s16e1.jpg","air_date":"2025-01-13"},
          {"episode_number":2,"name":"Folge 2","overview":"","still_path":null,"air_date":"2025-01-14"}
        ]}
        """;

    private const string Season15Json = """
        {"episodes":[
          {"episode_number":200,"name":"Folge 200","overview":"Ein Gemälde.","still_path":"/s15e200.jpg","air_date":"2025-01-10"}
        ]}
        """;

    private readonly Mock<HttpMessageHandler> _handlerMock;
    private readonly List<string> _requestedUrls = new();
    private readonly ManualTimeProvider _timeProvider = new();
    private readonly TmdbEpisodeLookup _lookup;

    public TmdbEpisodeLookupTests()
    {
        _handlerMock = new Mock<HttpMessageHandler>();
        _handlerMock
            .Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .Returns((HttpRequestMessage req, CancellationToken _) =>
            {
                var url = req.RequestUri!.ToString();
                _requestedUrls.Add(url);
                var body = url switch
                {
                    _ when url.Contains("/tv/42/season/16", StringComparison.Ordinal) => Season16Json,
                    _ when url.Contains("/tv/42/season/15", StringComparison.Ordinal) => Season15Json,
                    _ when url.Contains("/tv/42/season/0", StringComparison.Ordinal) => """{"episodes":[]}""",
                    _ when url.Contains("/tv/42?", StringComparison.Ordinal) => SeriesJson,
                    _ when url.Contains("image.tmdb.org", StringComparison.Ordinal) => "JPEGDATA",
                    _ => null
                };
                return Task.FromResult(body is null
                    ? new HttpResponseMessage(HttpStatusCode.NotFound)
                    : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
            });

        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(_handlerMock.Object, disposeHandler: false));
        _lookup = new TmdbEpisodeLookup(factory.Object, Mock.Of<ILogger<TmdbEpisodeLookup>>(), _timeProvider);
    }

    [Theory]
    [InlineData("12345", 12345)]
    [InlineData(" 12345 ", 12345)]
    [InlineData("https://www.themoviedb.org/tv/12345-bares-fur-rares", 12345)]
    [InlineData("https://www.themoviedb.org/tv/12345-bares-fur-rares/season/16", 12345)]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("bares", null)]
    public void ParseSeriesId_ShouldReadIdOrLink(string? value, int? expected)
    {
        // Arrange / Act
        var result = TmdbEpisodeLookup.ParseSeriesId(value);

        // Assert
        Assert.Equal(expected, result);
    }

    [Fact]
    public async Task FindEpisodeByAirDateAsync_ShouldMatchByDate_RegardlessOfSeasonNumber()
    {
        // Arrange
        var date = new DateOnly(2025, 1, 13);

        // Act
        var episode = await _lookup.FindEpisodeByAirDateAsync(42, "key", date, "Bares für Rares vom 13. Januar 2025", CancellationToken.None);

        // Assert
        Assert.NotNull(episode);
        Assert.Equal(16, episode!.SeasonNumber);
        Assert.Equal(1, episode.EpisodeNumber);
        Assert.Equal("Eine Taschenuhr.", episode.Overview);
        Assert.Equal("/s16e1.jpg", episode.StillPath);
    }

    [Fact]
    public async Task FindEpisodeByAirDateAsync_ShouldFindDateInPreviousSeason_WhenSeasonBoundaryIsNotNewYear()
    {
        // Arrange: 10.01.2025 belongs to TMDB season 15, although "Staffel 2025" in the library.
        var date = new DateOnly(2025, 1, 10);

        // Act
        var episode = await _lookup.FindEpisodeByAirDateAsync(42, "key", date, "x", CancellationToken.None);

        // Assert
        Assert.NotNull(episode);
        Assert.Equal(15, episode!.SeasonNumber);
        Assert.Equal(200, episode.EpisodeNumber);
    }

    [Fact]
    public async Task FindEpisodeByAirDateAsync_ShouldReturnNull_WhenNoEpisodeAiredThatDay()
    {
        // Arrange
        var date = new DateOnly(2025, 1, 15);

        // Act
        var episode = await _lookup.FindEpisodeByAirDateAsync(42, "key", date, "x", CancellationToken.None);

        // Assert
        Assert.Null(episode);
    }

    [Fact]
    public async Task FindEpisodeByAirDateAsync_ShouldSendApiKeyAsQuery_AndAskForGerman()
    {
        // Arrange
        var date = new DateOnly(2025, 1, 13);

        // Act
        await _lookup.FindEpisodeByAirDateAsync(42, "abc", date, "x", CancellationToken.None);

        // Assert
        Assert.All(_requestedUrls, u => Assert.Contains("api_key=abc", u, StringComparison.Ordinal));
        Assert.All(_requestedUrls, u => Assert.Contains("language=de-DE", u, StringComparison.Ordinal));
    }

    [Fact]
    public async Task FindEpisodeByAirDateAsync_ShouldSendReadAccessTokenAsBearer()
    {
        // Arrange
        HttpRequestMessage? captured = null;
        _handlerMock
            .Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .Returns((HttpRequestMessage req, CancellationToken _) =>
            {
                captured = req;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            });

        // Act
        var episode = await _lookup.FindEpisodeByAirDateAsync(42, "eyJhbGciOi.payload.sig", new DateOnly(2025, 1, 13), "x", CancellationToken.None);

        // Assert
        Assert.Null(episode);
        Assert.NotNull(captured);
        Assert.Equal("Bearer", captured!.Headers.Authorization?.Scheme);
        Assert.DoesNotContain("api_key", captured.RequestUri!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task FindEpisodeByAirDateAsync_ShouldReuseCachedSeason()
    {
        // Arrange
        var date = new DateOnly(2025, 1, 13);
        await _lookup.FindEpisodeByAirDateAsync(42, "key", date, "x", CancellationToken.None);
        var firstCount = _requestedUrls.Count;

        // Act
        await _lookup.FindEpisodeByAirDateAsync(42, "key", date.AddDays(1), "x", CancellationToken.None);

        // Assert
        Assert.Equal(firstCount, _requestedUrls.Count);
    }

    [Fact]
    public async Task FindEpisodeByAirDateAsync_ShouldRefetchSeason_AfterItExpired()
    {
        // Arrange
        var date = new DateOnly(2025, 1, 13);
        await _lookup.FindEpisodeByAirDateAsync(42, "key", date, "x", CancellationToken.None);
        var firstCount = _requestedUrls.Count;
        _timeProvider.Advance(TimeSpan.FromHours(2));

        // Act
        await _lookup.FindEpisodeByAirDateAsync(42, "key", date, "x", CancellationToken.None);

        // Assert
        Assert.Equal(firstCount + 1, _requestedUrls.Count);
    }

    [Fact]
    public void ChooseEpisode_ShouldPickClearTitleMatch_WhenSeveralEpisodesAiredOnOneDay()
    {
        // Arrange
        var day = new DateOnly(2025, 3, 1);
        var episodes = new[]
        {
            new TmdbEpisode(16, 40, "Bares für Rares", "a", string.Empty, day),
            new TmdbEpisode(16, 41, "Die Lieblingsstücke der Händler", "b", string.Empty, day)
        };

        // Act
        var chosen = TmdbEpisodeLookup.ChooseEpisode(episodes, "Bares für Rares - Die Lieblingsstücke der Händler");

        // Assert
        Assert.Equal(41, chosen?.EpisodeNumber);
    }

    [Fact]
    public void ChooseEpisode_ShouldReturnNull_WhenSeveralEpisodesAreEquallyLikely()
    {
        // Arrange
        var day = new DateOnly(2025, 3, 1);
        var episodes = new[]
        {
            new TmdbEpisode(16, 40, "Folge 40", "a", string.Empty, day),
            new TmdbEpisode(16, 41, "Folge 41", "b", string.Empty, day)
        };

        // Act
        var chosen = TmdbEpisodeLookup.ChooseEpisode(episodes, "Bares für Rares vom 1. März 2025");

        // Assert
        Assert.Null(chosen);
    }

    [Fact]
    public async Task DownloadStillAsync_ShouldStoreImage()
    {
        // Arrange
        var path = Path.Combine(Path.GetTempPath(), $"thumb_{Guid.NewGuid():N}.jpg");

        try
        {
            // Act
            var stored = await _lookup.DownloadStillAsync("/s16e1.jpg", path, CancellationToken.None);

            // Assert
            Assert.True(stored);
            Assert.Equal("JPEGDATA", await File.ReadAllTextAsync(path));
            Assert.Contains(_requestedUrls, u => u == "https://image.tmdb.org/t/p/original/s16e1.jpg");
        }
        finally
        {
            File.Delete(path);
        }
    }
}
