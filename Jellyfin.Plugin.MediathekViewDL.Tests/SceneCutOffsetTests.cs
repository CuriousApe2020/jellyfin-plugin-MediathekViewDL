using System.Linq;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Sync;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class SceneCutOffsetTests
{
    private const double Frame = 0.04;

    private static readonly double[] _cuts = [5.16, 9.6, 11.44, 17.2, 21.04, 26.8, 30.12, 34.56, 40.0, 43.28];

    [Fact]
    public void Find_ReturnsTheShift_WhenTheOtherVersionHasMoreAtTheStart()
    {
        // Arrange: the English version starts with a 2.36 s channel ident.
        var other = _cuts.Select(c => c + 2.36).Prepend(2.36).ToArray();

        // Act
        var offset = SceneCutOffset.Find(_cuts, other, 0, 60, 1.5 * Frame);

        // Assert
        Assert.NotNull(offset);
        Assert.Equal(2.36, offset.Value, 3);
    }

    [Fact]
    public void Find_ReturnsANegativeShift_WhenTheReferenceHasMoreAtTheStart()
    {
        // Arrange
        var other = _cuts.Select(c => c - 1.2).Where(c => c > 0).ToArray();

        // Act
        var offset = SceneCutOffset.Find(_cuts, other, 0, 60, 1.5 * Frame);

        // Assert
        Assert.NotNull(offset);
        Assert.Equal(-1.2, offset.Value, 3);
    }

    [Fact]
    public void Find_ToleratesMissedAndExtraCuts()
    {
        // Arrange: two cuts not detected in the other version, one extra detected.
        var other = _cuts.Select(c => c + 0.52).Where((_, i) => i != 3 && i != 7).Append(28.0).Order().ToArray();

        // Act
        var offset = SceneCutOffset.Find(_cuts, other, 0, 60, 1.5 * Frame);

        // Assert
        Assert.NotNull(offset);
        Assert.Equal(0.52, offset.Value, 3);
    }

    [Fact]
    public void Find_ReturnsNull_WhenTheCutsDoNotLineUp()
    {
        // Arrange
        double[] other = [1.0, 7.3, 8.9, 15.5, 23.7, 29.1, 36.4, 41.9];

        // Act
        var offset = SceneCutOffset.Find(_cuts, other, 0, 60, 1.5 * Frame);

        // Assert
        Assert.Null(offset);
    }

    [Fact]
    public void Find_ReturnsNull_WhenThereAreTooFewCuts()
    {
        // Arrange: a static scene - two cuts could line up by chance.
        double[] reference = [5.0, 9.0];
        double[] other = [6.0, 10.0];

        // Act
        var offset = SceneCutOffset.Find(reference, other, 0, 60, 1.5 * Frame);

        // Assert
        Assert.Null(offset);
    }

    [Fact]
    public void Decide_ReturnsConstant_WhenEveryCheckpointHasTheSameShift()
    {
        // Arrange
        double?[] offsets = [2.36, 2.36, null, 2.36];

        // Act
        var verdict = SceneCutOffset.Decide(offsets, Frame);

        // Assert
        Assert.Equal(SyncKind.Constant, verdict.Kind);
        Assert.Equal(2.36, verdict.Offset, 3);
    }

    [Fact]
    public void Decide_ReturnsDifferentEdit_WhenTheShiftChangesAlongTheFilm()
    {
        // Arrange: a scene of 5.76 s is missing in the middle of the other version.
        double?[] offsets = [2.36, 2.36, -3.4, -3.4];

        // Act
        var verdict = SceneCutOffset.Decide(offsets, Frame);

        // Assert
        Assert.Equal(SyncKind.DifferentEdit, verdict.Kind);
    }

    [Theory]
    [InlineData(null, 2.36, 2.36)]
    [InlineData(2.36, null, null)]
    public void Decide_ReturnsUnknown_WithoutTheStartOrASecondCheckpoint(double? first, double? second, double? third)
    {
        // Arrange
        double?[] offsets = [first, second, third];

        // Act
        var verdict = SceneCutOffset.Decide(offsets, Frame);

        // Assert
        Assert.Equal(SyncKind.Unknown, verdict.Kind);
    }

    [Theory]
    [InlineData(300, new[] { 0.0, 150.0 })]
    [InlineData(700, new[] { 0.0, 460.0 })]
    [InlineData(6000, new[] { 0.0, 1880.0, 3880.0, 5760.0 })]
    public void CheckpointStarts_SpreadsTheCheckpointsOverTheFilm(double length, double[] expected)
    {
        // Arrange
        // (length from the theory data)

        // Act
        var starts = LanguageVersionSync.CheckpointStarts(length);

        // Assert
        Assert.Equal(expected, starts);
    }

    [Fact]
    public void ParseCuts_AddsWhereReadingBegan()
    {
        // Arrange
        var output = "[Parsed_showinfo_2 @ 0x1] n:   0 pts:  69000 pts_time:2.76    duration:   1000\n" +
                     "[Parsed_showinfo_2 @ 0x1] n:   1 pts: 149000 pts_time:5.96    duration:   1000\n";

        // Act
        var cuts = LanguageVersionSync.ParseCuts(output, 100);

        // Assert
        Assert.Equal([102.76, 105.96], cuts.Select(c => System.Math.Round(c, 2)));
    }

    [Theory]
    [InlineData("1,-0.021333,\n0,0.000000\n1,0.000000,\n", 0.021333)]
    [InlineData("0,0.021000\n1,0.000000\n", 0)]
    [InlineData("", 0)]
    public void ParseLead_ReadsHowFarTheFirstPacketLiesBeforeZero(string output, double expected)
    {
        // Arrange
        // (ffprobe output from the theory data)

        // Act
        var lead = LanguageVersionSync.ParseLead(output);

        // Assert
        Assert.Equal(expected, lead, 6);
    }

    [Fact]
    public void Decide_ReturnsConstant_WithoutTheStart_WhenThreeCheckpointsAgree()
    {
        // Arrange: dark opening titles - as measured for "Bluff" on the user's library.
        double?[] offsets = [null, -0.000, -0.000, 0.000];

        // Act
        var verdict = SceneCutOffset.Decide(offsets, Frame);

        // Assert
        Assert.Equal(SyncKind.Constant, verdict.Kind);
    }
}
