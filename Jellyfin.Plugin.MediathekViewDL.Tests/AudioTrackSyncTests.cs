using System;
using System.Linq;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Sync;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class AudioTrackSyncTests
{
    /// <summary>
    /// A loudness curve with "events" (a door, a note) at the given seconds on a quiet floor, plus
    /// noise of its own (the voices of one language).
    /// </summary>
    private static AudioTrackSync.Envelope Track(double start, double length, double[] events, int seed)
    {
        var random = new Random(seed);
        var levels = Enumerable.Range(0, (int)(length / AudioTrackSync.Hop))
            .Select(i => -60 + (random.NextDouble() * 6))
            .ToArray();
        foreach (var e in events)
        {
            var at = (int)Math.Round((e - start) / AudioTrackSync.Hop);
            for (var k = at; k < at + 15 && k >= 0 && k < levels.Length; k++)
            {
                levels[k] = -20;
            }
        }

        return new AudioTrackSync.Envelope(start, levels);
    }

    private static double[] Events(int seed, double until)
    {
        var random = new Random(seed);
        var events = new System.Collections.Generic.List<double>();
        for (var t = 0.5; t < until; t += 0.4 + (random.NextDouble() * 2.5))
        {
            events.Add(Math.Round(t, 2));
        }

        return events.ToArray();
    }

    [Fact]
    public void BestLag_FindsTheShift_WhenTheOtherTrackHasMoreAtTheStart()
    {
        // Arrange: same music and effects; the English track starts 2.36 s later.
        var shared = Events(1, 200);
        var reference = Track(0, 120, shared, seed: 10);
        var other = Track(0, 200, shared.Select(e => e + 2.36).ToArray(), seed: 20);

        // Act
        var match = AudioTrackSync.BestLag(reference, other, -10, 60);

        // Assert
        Assert.NotNull(match);
        Assert.Equal(2.36, match.Value.Lag, 2);
        Assert.True(match.Value.Score >= AudioTrackSync.MinRatio * match.Value.NextBest);
    }

    [Fact]
    public void BestLag_DoesNotStandOut_ForAnUnrelatedTrack()
    {
        // Arrange
        var reference = Track(0, 120, Events(1, 200), seed: 10);
        var other = Track(0, 200, Events(2, 200), seed: 20);

        // Act
        var match = AudioTrackSync.BestLag(reference, other, -10, 60);

        // Assert
        Assert.NotNull(match);
        Assert.True(match.Value.Score < AudioTrackSync.MinRatio * match.Value.NextBest);
    }

    [Fact]
    public void Decide_ReturnsConstant_WhenTheCheckpointsAgree()
    {
        // Arrange
        double?[] offsets = [2.3596, 2.3607, null, 2.3617];

        // Act
        var verdict = AudioTrackSync.Decide(offsets);

        // Assert
        Assert.Equal(SyncKind.Constant, verdict.Kind);
        Assert.Equal(2.3607, verdict.Offset, 4);
    }

    [Theory]
    [InlineData(2.36, 2.36, -3.53)]
    [InlineData(null, 2.36, 2.36)]
    [InlineData(2.36, null, null)]
    public void Decide_LeavesItToThePicture_WhenTheCheckpointsDisagreeOrAreMissing(double? first, double? second, double? third)
    {
        // Arrange
        double?[] offsets = [first, second, third];

        // Act
        var verdict = AudioTrackSync.Decide(offsets);

        // Assert: sound alone never claims a different edit.
        Assert.Equal(SyncKind.Unknown, verdict.Kind);
    }

    [Fact]
    public void ParseEnvelope_ReadsTheLevelsAndWhereTheyStart()
    {
        // Arrange
        var output = "frame:0    pts:1024    pts_time:0.128\nlavfi.astats.Overall.RMS_level=-inf\n" +
                     "frame:1    pts:1104    pts_time:0.138\nlavfi.astats.Overall.RMS_level=-23.5\n";

        // Act
        var envelope = AudioTrackSync.ParseEnvelope(output, 300);

        // Assert
        Assert.Equal(300.128, envelope.Start, 3);
        Assert.Equal([-100, -23.5], envelope.Levels);
    }

    [Fact]
    public void Onsets_MarksWhereTheLoudnessRises()
    {
        // Arrange
        double[] levels = [-60, -60, -20, -20, -60, -60];

        // Act
        var onsets = AudioTrackSync.Onsets(levels);

        // Assert
        Assert.Equal(2, Array.IndexOf(onsets, onsets.Max()));
    }

    [Theory]
    [InlineData("Feuerball", 0.020, 0.021, -0.017, 0.020)]
    [InlineData("Moonraker", -0.080, -0.040, -0.040, -0.040)]
    [InlineData("The Founder", null, -0.009, 0.004, 0.002)]
    [InlineData("Der Morgen stirbt nie", 0.024, 0.041, 0.044, -0.071)]
    public void Decide_AcceptsRealMeasurements_WithAFewMillisecondsOfSpreadAndOneOutlier(string film, double? a, double? b, double? c, double? d)
    {
        // Arrange: measured on the user's library (0.0.0.43 rejected these as unclear).
        double?[] offsets = [a, b, c, d];

        // Act
        var verdict = AudioTrackSync.Decide(offsets);

        // Assert
        Assert.True(verdict.Kind == SyncKind.Constant, film);
        Assert.InRange(verdict.Offset, -0.05, 0.05);
    }

    [Theory]
    [InlineData(0.000, null, null, null)]
    [InlineData(null, null, -0.202, null)]
    [InlineData(2.36, 2.36, -3.53, -3.53)]
    public void Decide_StaysUnclear_ForASingleCheckpointOrADifferentEdit(double? a, double? b, double? c, double? d)
    {
        // Arrange
        double?[] offsets = [a, b, c, d];

        // Act
        var verdict = AudioTrackSync.Decide(offsets);

        // Assert
        Assert.Equal(SyncKind.Unknown, verdict.Kind);
    }
}
