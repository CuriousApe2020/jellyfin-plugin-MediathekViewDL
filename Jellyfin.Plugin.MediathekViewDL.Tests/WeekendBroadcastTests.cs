using System;
using System.Collections.Generic;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using MediathekView.Api.Models;
using MediathekView.Api.Models.ResourceItem;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class WeekendBroadcastTests
{
    [Theory]
    [InlineData("2026-12-04T14:05:00Z", false)] // Friday afternoon
    [InlineData("2026-12-05T14:05:00Z", true)] // Saturday
    [InlineData("2026-12-06T22:30:00Z", true)] // Sunday 23:30 in Germany
    [InlineData("2026-12-06T23:30:00Z", false)] // already Monday 00:30 in Germany
    [InlineData("2026-12-04T23:30:00Z", true)] // already Saturday 00:30 in Germany
    public void IsWeekendBroadcast_ShouldUseGermanLocalDay(string utc, bool expected)
    {
        // Arrange
        var item = new ResultItemDto
        {
            Id = "id",
            Title = "Folge",
            Topic = "Bares für Rares",
            Channel = "ZDF",
            Description = string.Empty,
            Timestamp = DateTimeOffset.Parse(utc, System.Globalization.CultureInfo.InvariantCulture),
            VideoUrls = new List<VideoUrlDto>(),
            SubtitleUrls = new List<SubtitleUrlDto>(),
            ExternalIds = new List<ExternalId>()
        };

        // Act
        var result = SubscriptionProcessor.IsWeekendBroadcast(item);

        // Assert
        Assert.Equal(expected, result);
    }
}
