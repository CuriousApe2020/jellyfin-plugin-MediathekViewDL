using System.Linq;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Helpers;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class UpgradeStreamMergeTests
{
    private static string[] Maps(string[] args) =>
        args.Select((a, i) => (a, i)).Where(x => x.a == "-map").Select(x => args[x.i + 1]).ToArray();

    [Fact]
    public void BuildArguments_ShouldKeepOldSubtitlesAndForeignAudio_AndOnlyNewSubtitlesInOtherLanguages()
    {
        // Arrange: the case checked with real ffmpeg - old file with a hand-added English track and a
        // German subtitle, new download with German and French subtitles.
        var oldTracks = UpgradeStreamMerge.Parse("0,video\n1,audio,deu\n2,audio,eng\n3,subtitle,deu\n");
        var newTracks = UpgradeStreamMerge.Parse("0,video\n1,audio,deu\n2,subtitle,deu\n3,subtitle,fra\n");

        // Act
        var args = UpgradeStreamMerge.BuildArguments(newTracks, oldTracks, "new.mkv", "old.mkv", "out.mkv")!;

        // Assert: new video, new German audio, old English audio, new French + old German subtitle.
        Assert.Equal(new[] { "0:0", "0:1", "1:2", "0:3", "1:3" }, Maps(args));
        Assert.Equal(new[] { "-y", "-i", "new.mkv", "-i", "old.mkv" }, args.Take(5));
        Assert.Equal(new[] { "-map_metadata", "0", "-c", "copy", "out.mkv" }, args.TakeLast(5));
    }

    [Fact]
    public void BuildArguments_ShouldReturnNull_WhenTheOldFileHasNothingToKeep()
    {
        // Arrange: what the plugin itself writes - one video, one audio in the same language.
        var oldTracks = UpgradeStreamMerge.Parse("0,video\n1,audio,deu\n");
        var newTracks = UpgradeStreamMerge.Parse("0,video\n1,audio,deu\n2,subtitle,deu\n");

        // Act
        var args = UpgradeStreamMerge.BuildArguments(newTracks, oldTracks, "new.mkv", "old.mkv", "out.mkv");

        // Assert: the download is used as it is, subtitle included.
        Assert.Null(args);
    }

    [Fact]
    public void BuildArguments_ShouldDropAnUntaggedOldAudioTrack_AsItCannotBeToldApartFromTheNewOne()
    {
        // Arrange
        var oldTracks = UpgradeStreamMerge.Parse("0,video\n1,audio\n2,attachment\n");
        var newTracks = UpgradeStreamMerge.Parse("0,video\n1,audio,deu\n");

        // Act
        var args = UpgradeStreamMerge.BuildArguments(newTracks, oldTracks, "new.mkv", "old.mkv", "out.mkv")!;

        // Assert: the attachment is kept, the untagged audio is not.
        Assert.Equal(new[] { "0:0", "0:1", "1:2" }, Maps(args));
    }

    [Fact]
    public void Parse_ShouldNormalizeLanguagesToTheFormThePluginWrites_AndSkipUnreadableLines()
    {
        // Arrange
        const string Output = "0,video\n1,audio,ger\n2,subtitle,en\nnot a line\n";

        // Act
        var tracks = UpgradeStreamMerge.Parse(Output);

        // Assert
        Assert.Equal(new[] { null, "deu", "eng" }, tracks.Select(t => t.Language));
    }

    [Fact]
    public void BuildArguments_ShouldKeepAnAudioDescriptionThePluginBuiltIn_EvenInTheNewDownloadsLanguage()
    {
        // Arrange: the old film holds a German audio description the plugin added; the new download has German too.
        var oldTracks = new[] { new ProbedTrack(0, "video", null), new ProbedTrack(1, "audio", "deu"), new ProbedTrack(2, "audio", "deu", IsPluginTrack: true) };
        var newTracks = UpgradeStreamMerge.Parse("0,video\n1,audio,deu\n");

        // Act
        var args = UpgradeStreamMerge.BuildArguments(newTracks, oldTracks, "new.mkv", "old.mkv", "out.mkv");

        // Assert
        Assert.NotNull(args);
        Assert.Equal(new[] { "0:0", "0:1", "1:2" }, Maps(args!));
    }
}
