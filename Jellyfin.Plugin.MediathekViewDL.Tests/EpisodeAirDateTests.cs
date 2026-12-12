using System;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class EpisodeAirDateTests
{
    [Theory]
    [InlineData(2025, 1, 13, 22, 30, 2025, 1, 13)] // 23:30 CET is still the 13th
    [InlineData(2025, 1, 13, 23, 30, 2025, 1, 14)] // 00:30 CET is already the 14th
    [InlineData(2025, 7, 13, 22, 30, 2025, 7, 14)] // 00:30 CEST (summer time)
    public void ToGermanDate_ShouldConvertUtcToGermanCalendarDay(int y, int mo, int d, int h, int mi, int ey, int em, int ed)
    {
        // Arrange
        var utc = new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Utc);

        // Act
        var result = EpisodeAirDate.ToGermanDate(utc);

        // Assert
        Assert.Equal(new DateOnly(ey, em, ed), result);
    }
}
