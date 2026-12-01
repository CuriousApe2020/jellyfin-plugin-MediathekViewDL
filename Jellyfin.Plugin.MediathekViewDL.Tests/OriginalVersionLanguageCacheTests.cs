using System;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class OriginalVersionLanguageCacheTests
{
    private const string Url = "https://www.ardmediathek.de/video/Y3JpZDovL2Rhc2Vyc3RlLmRlL2FiYzEyMw";

    private readonly ManualTimeProvider _clock = new();
    private readonly OriginalVersionLanguageCache _cache;

    public OriginalVersionLanguageCacheTests()
    {
        _cache = new OriginalVersionLanguageCache(_clock);
    }

    [Fact]
    public void Remember_ShouldNotKeepUnavailableAnswers()
    {
        // Arrange
        var lookup = OriginalVersionLanguageLookup.Unavailable;

        // Act
        _cache.Remember(Url, lookup);

        // Assert
        Assert.False(_cache.TryGet(Url, out _));
        Assert.Equal(0, _cache.Count);
    }

    [Theory]
    [InlineData(OriginalVersionLanguageOutcome.Found, 30)]
    [InlineData(OriginalVersionLanguageOutcome.Gone, 7)]
    [InlineData(OriginalVersionLanguageOutcome.NotNamed, 1)]
    public void TryGet_ShouldKeepAnAnswerForItsLifetime_ThenForgetIt(OriginalVersionLanguageOutcome outcome, int days)
    {
        // Arrange
        var lookup = new OriginalVersionLanguageLookup(outcome, outcome == OriginalVersionLanguageOutcome.Found ? "eng" : null);
        _cache.Remember(Url, lookup);

        // Act
        _clock.Advance(TimeSpan.FromDays(days) - TimeSpan.FromMinutes(1));
        var keptJustBefore = _cache.TryGet(Url, out var remembered);
        _clock.Advance(TimeSpan.FromMinutes(2));
        var keptJustAfter = _cache.TryGet(Url, out _);

        // Assert
        Assert.True(keptJustBefore);
        Assert.Equal(lookup, remembered);
        Assert.False(keptJustAfter);
    }

    [Fact]
    public void TryGet_ShouldTreatUrlsCaseSensitively()
    {
        // Arrange: ARD item ids are base64 - two URLs differing only in case are different items.
        _cache.Remember(Url, OriginalVersionLanguageLookup.FromLanguage("eng"));

        // Act
        var found = _cache.TryGet(Url.ToUpperInvariant(), out _);

        // Assert
        Assert.False(found);
    }

    [Fact]
    public void FromLanguage_ShouldReportNotNamed_WhenLanguageIsEmpty()
    {
        // Arrange / Act
        var lookup = OriginalVersionLanguageLookup.FromLanguage(" ");

        // Assert
        Assert.Equal(OriginalVersionLanguageOutcome.NotNamed, lookup.Outcome);
        Assert.Null(lookup.Language);
    }
}
