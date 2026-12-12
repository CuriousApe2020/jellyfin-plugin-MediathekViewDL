using System;
using System.Collections.Generic;
using System.IO;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using MediathekView.Api.Models;
using MediathekView.Api.Models.ResourceItem;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class BroadcastDateTests
{
    private static ResultItemDto CreateItem(string title, string videoUrl, string timestampUtc) => new()
    {
        Id = "id",
        Title = title,
        Topic = "Bares für Rares",
        Channel = "ZDF",
        Description = string.Empty,
        Timestamp = DateTimeOffset.Parse(timestampUtc, System.Globalization.CultureInfo.InvariantCulture),
        VideoUrls = new List<VideoUrlDto> { new() { Url = videoUrl, Quality = 3 } },
        SubtitleUrls = new List<SubtitleUrlDto>(),
        ExternalIds = new List<ExternalId>()
    };

    [Theory]
    [InlineData("Schulze & Schultze oder \"Der doppelte Horst\" - Die Trödel-Show vom 17. Oktober 2024", 2024, 10, 17)]
    [InlineData("Bares für Rares vom 5. Juli 2023 - Die Trödel-Show mit Horst Lichter", 2023, 7, 5)]
    [InlineData("Bares für Rares vom 8. März 2023", 2023, 3, 8)]
    [InlineData("3. Liga 2024 - Zusammenfassung vom 5. Mai 2024", 2024, 5, 5)]
    [InlineData("Folge vom 17.10.2024", 2024, 10, 17)]
    public void FromText_ShouldReadGermanDates(string text, int y, int m, int d)
    {
        // Arrange / Act
        var result = BroadcastDate.FromText(text);

        // Assert
        Assert.Equal(new DateOnly(y, m, d), result);
    }

    [Theory]
    [InlineData("Beeindruckende Handarbeit - Die Trödel-Show mit Horst Lichter")]
    [InlineData("Wer setzt sich ins Eis? (S2026/E223)")]
    [InlineData("Bares für Rares vom 31. Februar 2024")]
    [InlineData(null)]
    public void FromText_ShouldReturnNull_WithoutValidDate(string? text)
    {
        // Arrange / Act
        var result = BroadcastDate.FromText(text);

        // Assert
        Assert.Null(result);
    }

    [Fact]
    public void FromVideoUrl_ShouldReadZdfDate()
    {
        // Arrange / Act
        var result = BroadcastDate.FromVideoUrl("https://nrodlzdf-a.akamaihd.net/none/zdf/26/12/261211_1505_sendung_bfr/3/261211_1505_sendung_bfr_6660k_p37v17.mp4");

        // Assert
        Assert.Equal(new DateOnly(2026, 12, 11), result);
    }

    [Fact]
    public void OfItem_ShouldPreferVideoUrl_ThenTitle_ThenTimestamp()
    {
        // Arrange
        var rerun = CreateItem("Bares für Rares vom 20. April 2024 - Die Trödel-Show mit Horst Lichter (S2023/E10)", "https://x/zdf/23/01/230117_1505_sendung_bfr/2/a.mp4", "2026-12-12T06:00:00Z");
        var fromTitle = CreateItem("Zwei Automaten in einem - Die Trödel-Show vom 18. Oktober 2024", "https://example.com/video.mp4", "2026-12-05T14:05:00Z");
        var fromTimestamp = CreateItem("Folge", "https://example.com/video.mp4", "2026-12-04T23:30:00Z");

        // Act / Assert
        Assert.Equal(new DateOnly(2023, 1, 17), BroadcastDate.OfItem(rerun));
        Assert.Equal(new DateOnly(2024, 10, 18), BroadcastDate.OfItem(fromTitle));
        Assert.Equal(new DateOnly(2026, 12, 5), BroadcastDate.OfItem(fromTimestamp));
    }

    [Fact]
    public void CandidatesOf_ShouldListAddressAndTitleDays()
    {
        // Arrange: ZDF titles this rerun after a later rerun day; the address names the first broadcast.
        var rerun = CreateItem("Bares für Rares vom 20. April 2024 - Die Trödel-Show mit Horst Lichter (S2023/E10)", "https://x/zdf/23/01/230117_1505_sendung_bfr/2/a.mp4", "2026-12-12T06:00:00Z");

        // Act
        var days = BroadcastDate.CandidatesOf(rerun);

        // Assert
        Assert.Equal(new[] { new DateOnly(2023, 1, 17), new DateOnly(2024, 4, 20) }, days);
    }
}

public class LocalAiredDatesTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"aired_{Guid.NewGuid():N}");

    public LocalAiredDatesTests()
    {
        Directory.CreateDirectory(Path.Combine(_directory, "Staffel 2024"));
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void Scan_ShouldReadAiredTitleAndFileNameDates()
    {
        // Arrange
        var season = Path.Combine(_directory, "Staffel 2024");
        File.WriteAllText(Path.Combine(season, "S2024E187 - Zwei Automaten.nfo"), "<episodedetails><title>Zwei Automaten</title><aired>2024-10-18</aired></episodedetails>");
        File.WriteAllText(Path.Combine(season, "S2024E188 - X.nfo"), "<episodedetails><title>Bares für Rares vom 21. Oktober 2024</title></episodedetails>");
        File.WriteAllText(Path.Combine(season, "S2024E189 - Bares für Rares vom 22. Oktober 2024.mkv"), string.Empty);
        File.WriteAllText(Path.Combine(season, "S2024E190 - Kaputt.nfo"), "<episodedetails><title>Kaputt");

        // Act
        var dates = LocalAiredDates.Scan(_directory);

        // Assert
        Assert.True(dates.TryGetByDate(new DateOnly(2024, 10, 18), out var first));
        Assert.EndsWith("S2024E187 - Zwei Automaten", first);
        Assert.True(dates.TryGetByDate(new DateOnly(2024, 10, 21), out _));
        Assert.True(dates.TryGetByDate(new DateOnly(2024, 10, 22), out _));
        Assert.True(dates.TryGetDateOf(Path.Combine(season, "S2024E187 - Zwei Automaten.mkv"), out var day));
        Assert.Equal(new DateOnly(2024, 10, 18), day);
        Assert.False(dates.TryGetByDate(new DateOnly(2024, 10, 17), out _));
    }

    [Fact]
    public void Scan_ShouldIgnoreSeriesAndSeasonNfo_AndPointAtTheVideo()
    {
        // Arrange: the series premiered on the day episode 1 was broadcast - which is not on disk.
        var season = Path.Combine(_directory, "Staffel 2024");
        File.WriteAllText(Path.Combine(_directory, "tvshow.nfo"), "<tvshow><title>Bares für Rares</title><premiered>2024-10-01</premiered></tvshow>");
        File.WriteAllText(Path.Combine(season, "season.nfo"), "<season><premiered>2024-10-02</premiered></season>");
        File.WriteAllText(Path.Combine(season, "S2024E187 - Zwei Automaten.nfo"), "<episodedetails><aired>2024-10-18</aired></episodedetails>");
        File.WriteAllText(Path.Combine(season, "S2024E187 - Zwei Automaten.mkv"), string.Empty);

        // Act
        var dates = LocalAiredDates.Scan(_directory);

        // Assert
        Assert.False(dates.TryGetByDate(new DateOnly(2024, 10, 1), out _));
        Assert.False(dates.TryGetByDate(new DateOnly(2024, 10, 2), out _));
        Assert.True(dates.TryGetByDate(new DateOnly(2024, 10, 18), out var path));
        Assert.Equal(Path.Combine(season, "S2024E187 - Zwei Automaten.mkv"), path);
    }

    [Fact]
    public void Scan_ShouldFallBackToDateAdded_OnlyInNfosThePluginWrote()
    {
        // Arrange: an episode from before "aired" was written (14:05 UTC = 15:05 German time), and
        // an NFO from elsewhere whose "dateadded" is just when the file arrived.
        var season = Path.Combine(_directory, "Staffel 2024");
        File.WriteAllText(
            Path.Combine(season, "S2026E227 - Ein Unikat.nfo"),
            "<episodedetails><title>Ein Unikat</title><dateadded>2026-12-09 14:05:00</dateadded><uniqueid type=\"MediathekView\">abc</uniqueid></episodedetails>");
        File.WriteAllText(
            Path.Combine(season, "S2026E100 - Fremd.nfo"),
            "<episodedetails><title>Fremd</title><dateadded>2026-12-01 10:00:00</dateadded></episodedetails>");

        // Act
        var dates = LocalAiredDates.Scan(_directory);

        // Assert
        Assert.True(dates.TryGetByDate(new DateOnly(2026, 12, 9), out _));
        Assert.False(dates.TryGetByDate(new DateOnly(2026, 12, 1), out _));
    }

    [Fact]
    public void Scan_ShouldReturnEmpty_ForMissingDirectory()
    {
        // Arrange / Act
        var dates = LocalAiredDates.Scan(Path.Combine(_directory, "fehlt"));

        // Assert
        Assert.False(dates.TryGetByDate(new DateOnly(2024, 10, 18), out _));
    }
}
