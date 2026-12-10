using System;
using System.IO;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public sealed class RepeatBroadcastDetectorTests : IDisposable
{
    private readonly string _directory;

    public RepeatBroadcastDetectorTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "repeat-detector-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void NormalizeTitle_ShouldMatchSanitizedFileNameAndBroadcasterTitle()
    {
        // Arrange
        var broadcaster = "„Ungeliebte Teufelchen“ · Gemälde und mehr";
        var fileName = "_Ungeliebte Teufelchen_ · Gemälde und mehr";

        // Act
        var first = RepeatBroadcastDetector.NormalizeTitle(broadcaster);
        var second = RepeatBroadcastDetector.NormalizeTitle(fileName);

        // Assert
        Assert.Equal("ungeliebteteufelchengemäldeundmehr", first);
        Assert.Equal(first, second);
    }

    [Theory]
    [InlineData("S2025E49 - Flohmarktfund · Silberbesteck und mehr - 2025-12-13", null)]
    [InlineData("S2025E49 - Flohmarktfund · Silberbesteck und mehr", null)]
    [InlineData("S2025E49 - Flohmarktfund · Silberbesteck und mehr - 2025-12-13 19-30 [AD]", null)]
    [InlineData("S2025E49 - Flohmarktfund · Silberbesteck und mehr - 2025-12-13 - Kunst und Krempel", " - Kunst und Krempel")]
    [InlineData("S2025E49 - Flohmarktfund · Silberbesteck und mehr - 1080p", null)]
    public void TryParseEpisodeFileName_ShouldReadSlotAndTitle_WithoutDateSuffixOrMarkers(string fileName, string? suffix)
    {
        // Arrange (the file name is the input)

        // Act
        var found = RepeatBroadcastDetector.TryParseEpisodeFileName(fileName, suffix, out var season, out var episode, out var key);

        // Assert
        Assert.True(found);
        Assert.Equal(2025, season);
        Assert.Equal(49, episode);
        Assert.Equal("flohmarktfundsilberbesteckundmehr", key);
    }

    [Theory]
    [InlineData("Flohmarktfund · Silberbesteck und mehr - 2025-12-13")]
    [InlineData("S2025E49")]
    public void TryParseEpisodeFileName_ShouldReturnFalse_WithoutSlotOrTitle(string fileName)
    {
        // Arrange (the file name is the input)

        // Act
        var found = RepeatBroadcastDetector.TryParseEpisodeFileName(fileName, null, out _, out _, out _);

        // Assert
        Assert.False(found);
    }

    [Fact]
    public void IsOnDiskElsewhere_ShouldFlagARepeat_OnlyForAnotherEpisodeSlot()
    {
        // Arrange
        var season = Directory.CreateDirectory(Path.Combine(_directory, "Staffel 2025")).FullName;
        File.WriteAllText(Path.Combine(season, "S2025E49 - Flohmarktfund · Silberbesteck und mehr - 2025-12-13.mkv"), string.Empty);
        File.WriteAllText(Path.Combine(season, "S2025E49 - Flohmarktfund · Silberbesteck und mehr - 2025-12-13.nfo"), string.Empty);
        var onDisk = RepeatBroadcastDetector.ScanEpisodes(_directory, null);
        var key = RepeatBroadcastDetector.NormalizeTitle("Flohmarktfund · Silberbesteck und mehr");

        // Act
        var repeat = RepeatBroadcastDetector.IsOnDiskElsewhere(onDisk, key, 2026, 6, out var existing);
        var sameSlot = RepeatBroadcastDetector.IsOnDiskElsewhere(onDisk, key, 2025, 49, out _);
        var otherTitle = RepeatBroadcastDetector.IsOnDiskElsewhere(onDisk, "lokimminiaturformat", 2026, 6, out _);

        // Assert
        Assert.True(repeat);
        Assert.Equal((2025, 49), existing);
        Assert.False(sameSlot);
        Assert.False(otherTitle);
    }

    [Fact]
    public void ScanEpisodes_ShouldReturnEmpty_ForAMissingDirectory()
    {
        // Arrange
        var missing = Path.Combine(_directory, "gibt-es-nicht");

        // Act
        var onDisk = RepeatBroadcastDetector.ScanEpisodes(missing, null);

        // Assert
        Assert.Empty(onDisk);
    }
}
