using System;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Helpers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Sync;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class ForeignVideoReplacementTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"replace_{Guid.NewGuid():N}");

    public ForeignVideoReplacementTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        Directory.Delete(_dir, recursive: true);
    }

    private (DownloadJob Job, string Old, string New) Job(string audioDestination)
    {
        var old = Path.Combine(_dir, "Film.eng.mkv");
        var german = Path.Combine(_dir, "Film.mkv");
        File.WriteAllText(german, "german");
        var job = new DownloadJob { ItemId = "1", Title = "Film", ItemInfo = new VideoInfo { Title = "Film" }, ReplacesForeignVideo = old };
        job.DownloadItems.Add(new DownloadItem { JobType = DownloadType.FFmpegDownload, DestinationPath = german });
        job.DownloadItems.Add(new DownloadItem { JobType = DownloadType.AudioExtraction, SourceUrl = old, Language = "eng", DestinationPath = audioDestination });
        return (job, old, german);
    }

    [Fact]
    public void Complete_ShouldRemoveTheOldVideoAndTheTracksTheNewOneHolds_WhenItsAudioWasBuiltIn()
    {
        // Arrange
        var (job, old, german) = Job(EmbeddedAudioTrack.HistoryPath(Path.Combine(_dir, "Film.mkv"), "eng"));
        foreach (var name in new[] { "Film.eng.mkv", "Film.eng.eng.mka", "Film.eng.deu.mka", "Film.eng [AD].deu.mka", "Film.eng.nfo", "Film.eng.deu.vtt", "Film.eng-thumb.jpg" })
        {
            File.WriteAllText(Path.Combine(_dir, name), name);
        }

        // Act
        ForeignVideoReplacement.Complete(job, NullLogger.Instance);

        // Assert
        var names = Directory.GetFiles(_dir).Select(Path.GetFileName).Order(StringComparer.Ordinal);
        Assert.Equal(new[] { "Film [AD].deu.mka", "Film-thumb.jpg", "Film.deu.vtt", "Film.mkv" }, names);
    }

    [Fact]
    public void Complete_ShouldRemoveTheEnglishVersion_WhenItWasMergedIntoTheGermanOneOnDisk()
    {
        // Arrange: no download - both versions were on disk, the German one named by the plan.
        var old = Path.Combine(_dir, "Film.eng.mkv");
        var german = Path.Combine(_dir, "Film.mkv");
        File.WriteAllText(old, "english");
        File.WriteAllText(german, "german + english");
        var job = new DownloadJob { ItemId = "1", Title = "Film", ItemInfo = new VideoInfo { Title = "Film" }, ReplacesForeignVideo = old, ReplacementTarget = german };
        job.DownloadItems.Add(new DownloadItem { JobType = DownloadType.AudioExtraction, SourceUrl = old, Language = "eng", DestinationPath = EmbeddedAudioTrack.HistoryPath(german, "eng") });

        // Act
        ForeignVideoReplacement.Complete(job, NullLogger.Instance);

        // Assert
        Assert.Equal(new[] { "Film.mkv" }, Directory.GetFiles(_dir).Select(Path.GetFileName));
    }

    [Fact]
    public void Complete_ShouldMoveTheOldFilesToItsOwnVersion_WhenItIsCutDifferently()
    {
        // Arrange: the handler moved the old video to "Film - Englisch.mkv".
        var (job, _, _) = Job(Path.Combine(_dir, "Film - Englisch.mkv"));
        File.WriteAllText(Path.Combine(_dir, "Film - Englisch.mkv"), "english");
        File.WriteAllText(Path.Combine(_dir, "Film.eng.eng.vtt"), "subtitle");

        // Act
        ForeignVideoReplacement.Complete(job, NullLogger.Instance);

        // Assert
        var names = Directory.GetFiles(_dir).Select(Path.GetFileName).Order(StringComparer.Ordinal);
        Assert.Equal(new[] { "Film - Englisch.eng.vtt", "Film - Englisch.mkv", "Film.mkv" }, names);
    }
}
