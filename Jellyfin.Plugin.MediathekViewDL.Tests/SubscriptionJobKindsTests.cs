using System.Collections.Generic;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class SubscriptionJobKindsTests
{
    private static DownloadJob Job(params DownloadItem[] items)
    {
        var job = new DownloadJob { ItemId = "x", Title = "x", ItemInfo = new VideoInfo { Title = "x" } };
        foreach (var item in items)
        {
            job.DownloadItems.Add(item);
        }

        return job;
    }

    [Fact]
    public void CountJobKinds_ShouldTellNewDownloadsUpgradesAndTrackChecksApart()
    {
        // Arrange
        var newDownload = Job(new DownloadItem { DestinationPath = "/a.mkv", JobType = DownloadType.FFmpegDownload });
        var sameLengthUpgrade = Job(new DownloadItem { DestinationPath = "/b.mkv", ReplaceFilePath = "/b.mkv", JobType = DownloadType.FFmpegDownload });
        var newVersion = Job(new DownloadItem { DestinationPath = "/c - 1080p.mkv", JobType = DownloadType.FFmpegDownload });
        newVersion.VersionUpgrade = new VersionUpgrade("/c.mkv", "/c - 1080p.mkv", true, "720p", ["/c.mkv"], null);
        var trackCheck = Job(new DownloadItem { DestinationPath = "/d.eng.mka", ReplaceFilePath = "/d.eng.mka", JobType = DownloadType.AudioResync });
        var jobs = new List<DownloadJob> { newDownload, sameLengthUpgrade, newVersion, trackCheck, trackCheck };

        // Act
        var (newItems, upgrades, trackChecks) = SubscriptionProcessor.CountJobKinds(jobs);

        // Assert
        Assert.Equal((1, 2, 2), (newItems, upgrades, trackChecks));
    }
}
