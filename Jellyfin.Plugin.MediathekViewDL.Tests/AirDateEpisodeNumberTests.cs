using System;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class AirDateEpisodeNumberTests
{
    [Theory]
    // "Kunst + Krempel" 2026 as TheTVDB numbers it (aired order, season 2026).
    [InlineData(2026, 1, 3, 1)]
    [InlineData(2026, 1, 10, 2)]
    [InlineData(2026, 2, 8, 6)] // a Sunday
    [InlineData(2026, 2, 14, 7)]
    [InlineData(2026, 4, 4, 14)]
    [InlineData(2026, 4, 11, 15)]
    [InlineData(2026, 4, 18, 16)]
    [InlineData(2026, 9, 19, 38)]
    [InlineData(2026, 11, 28, 48)]
    public void FromAirDay_ShouldMatchTheTvdbNumbering_ForKunstUndKrempel2026(int year, int month, int day, int episode)
    {
        // Arrange
        var airDay = new DateOnly(year, month, day);

        // Act
        var (actualSeason, actualEpisode) = AirDateEpisodeNumber.FromAirDay(airDay);

        // Assert
        Assert.Equal(year, actualSeason);
        Assert.Equal(episode, actualEpisode);
    }

    [Theory]
    // 01.01.2027 is a Friday: its week (28.12.2026 - 03.01.2027) is week 1 of 2027, not week 53 of 2026.
    [InlineData(2027, 1, 2, 1)]
    [InlineData(2027, 1, 9, 2)]
    // 01.01.2022 is a Saturday: that Saturday is week 1, the following Saturday week 2.
    [InlineData(2022, 1, 1, 1)]
    [InlineData(2022, 1, 8, 2)]
    // Last day of 2026 (Thursday) is in week 53.
    [InlineData(2026, 12, 31, 53)]
    public void FromAirDay_ShouldKeepSeasonEqualToCalendarYear_AroundNewYear(int year, int month, int day, int episode)
    {
        // Arrange
        var airDay = new DateOnly(year, month, day);

        // Act
        var (actualSeason, actualEpisode) = AirDateEpisodeNumber.FromAirDay(airDay);

        // Assert
        Assert.Equal(year, actualSeason);
        Assert.Equal(episode, actualEpisode);
    }
}
