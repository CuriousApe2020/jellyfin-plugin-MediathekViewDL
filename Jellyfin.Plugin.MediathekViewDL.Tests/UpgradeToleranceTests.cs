using System;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class UpgradeToleranceTests
{
    [Theory]
    [InlineData("25/1", 25.0)]
    [InlineData("30000/1001", 29.97)]
    [InlineData("0/0", null)]
    [InlineData("garbage", null)]
    [InlineData(null, null)]
    public void ParseFrameRate_ShouldReadFfprobesFraction(string? fraction, double? expected)
    {
        // Arrange (the fraction is the input)

        // Act
        var fps = FFmpegService.ParseFrameRate(fraction);

        // Assert
        Assert.Equal(expected, fps.HasValue ? Math.Round(fps.Value, 2) : null);
    }

    [Theory]
    [InlineData(25.0, 0.04)]
    [InlineData(50.0, 0.02)]
    [InlineData(null, 0.04)]
    [InlineData(1000.0, 0.04)]
    public void For_ShouldBeOneFrame_FallingBackTo25Fps(double? frameRate, double expectedSeconds)
    {
        // Arrange (the frame rate is the input)

        // Act
        var tolerance = UpgradeTolerance.For(frameRate);

        // Assert
        Assert.Equal(expectedSeconds, tolerance.TotalSeconds, 6);
    }

    [Fact]
    public void IsSameLength_ShouldAcceptOneFrame_AndRejectTwo()
    {
        // Arrange
        var length = TimeSpan.FromSeconds(7451.36);

        // Act
        var oneFrame = UpgradeTolerance.IsSameLength(length + TimeSpan.FromSeconds(0.04), length, 25);
        var twoFrames = UpgradeTolerance.IsSameLength(length + TimeSpan.FromSeconds(0.08), length, 25);

        // Assert
        Assert.True(oneFrame);
        Assert.False(twoFrames);
    }
}
