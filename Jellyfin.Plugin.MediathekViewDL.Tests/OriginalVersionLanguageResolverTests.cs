using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class OriginalVersionLanguageResolverTests
{
    private const string ArdUrl = "https://www.ardmediathek.de/video/Y3JpZDovL2Rhc2Vyc3RlLmRlL2FiYzEyMw";

    private readonly ManualTimeProvider _clock = new();
    private readonly OriginalVersionLanguageCache _cache;

    public OriginalVersionLanguageResolverTests()
    {
        _cache = new OriginalVersionLanguageCache(_clock);
    }

    [Fact]
    public async Task TryGetOriginalVersionLanguageAsync_ShouldReturnNull_WhenUrlIsNullOrEmpty()
    {
        // Arrange
        var resolver = CreateResolver();

        // Act
        var forNull = await resolver.TryGetOriginalVersionLanguageAsync(null, CancellationToken.None);
        var forEmpty = await resolver.TryGetOriginalVersionLanguageAsync(string.Empty, CancellationToken.None);

        // Assert
        Assert.Null(forNull);
        Assert.Null(forEmpty);
    }

    [Fact]
    public async Task TryGetOriginalVersionLanguageAsync_ShouldDispatchToTheBroadcasterResolverThatCanHandleTheUrl()
    {
        // Arrange
        var ardResolverMock = new Mock<IBroadcasterOriginalVersionLanguageResolver>();
        ardResolverMock.Setup(x => x.CanResolve(It.IsAny<string>())).Returns(false);

        var arteResolverMock = new Mock<IBroadcasterOriginalVersionLanguageResolver>();
        arteResolverMock.Setup(x => x.CanResolve("https://www.arte.tv/de/videos/109067-000-A/")).Returns(true);
        arteResolverMock
            .Setup(x => x.LookUpOriginalVersionLanguageAsync("https://www.arte.tv/de/videos/109067-000-A/", It.IsAny<CancellationToken>()))
            .ReturnsAsync(OriginalVersionLanguageLookup.FromLanguage("fra"));

        var resolver = CreateResolver(ardResolverMock.Object, arteResolverMock.Object);

        // Act
        var result = await resolver.TryGetOriginalVersionLanguageAsync("https://www.arte.tv/de/videos/109067-000-A/", CancellationToken.None);

        // Assert
        Assert.Equal("fra", result);
        ardResolverMock.Verify(x => x.LookUpOriginalVersionLanguageAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task TryGetOriginalVersionLanguageAsync_ShouldReturnNull_WhenNoBroadcasterResolverCanHandleTheUrl()
    {
        // Arrange
        var unrelatedResolverMock = new Mock<IBroadcasterOriginalVersionLanguageResolver>();
        unrelatedResolverMock.Setup(x => x.CanResolve(It.IsAny<string>())).Returns(false);

        var resolver = CreateResolver(unrelatedResolverMock.Object);

        // Act
        var result = await resolver.TryGetOriginalVersionLanguageAsync("https://kika.de/video/12345", CancellationToken.None);

        // Assert
        Assert.Null(result);
    }

    [Theory]
    [InlineData(OriginalVersionLanguageOutcome.Found, "eng")]
    [InlineData(OriginalVersionLanguageOutcome.NotNamed, null)]
    [InlineData(OriginalVersionLanguageOutcome.Gone, null)]
    public async Task TryGetOriginalVersionLanguageAsync_ShouldAskTheBroadcasterOnlyOnce_WhenTheAnswerIsFinal(
        OriginalVersionLanguageOutcome outcome,
        string? language)
    {
        // Arrange: subscription runs repeat several times a day over largely the same items; asking
        // again for every item every run was over two thousand requests a day.
        var ardResolverMock = CreateArdResolverMock(new OriginalVersionLanguageLookup(outcome, language));
        var resolver = CreateResolver(ardResolverMock.Object);

        // Act
        var first = await resolver.TryGetOriginalVersionLanguageAsync(ArdUrl, CancellationToken.None);
        var second = await resolver.TryGetOriginalVersionLanguageAsync(ArdUrl, CancellationToken.None);

        // Assert
        Assert.Equal(language, first);
        Assert.Equal(language, second);
        ardResolverMock.Verify(x => x.LookUpOriginalVersionLanguageAsync(ArdUrl, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task TryGetOriginalVersionLanguageAsync_ShouldAskAgain_WhenTheBroadcasterWasUnavailable()
    {
        // Arrange: a network error says nothing about the item.
        var ardResolverMock = CreateArdResolverMock(OriginalVersionLanguageLookup.Unavailable);
        var resolver = CreateResolver(ardResolverMock.Object);

        // Act
        await resolver.TryGetOriginalVersionLanguageAsync(ArdUrl, CancellationToken.None);
        await resolver.TryGetOriginalVersionLanguageAsync(ArdUrl, CancellationToken.None);

        // Assert
        ardResolverMock.Verify(x => x.LookUpOriginalVersionLanguageAsync(ArdUrl, It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task TryGetOriginalVersionLanguageAsync_ShouldShareAnswersAcrossResolverInstances()
    {
        // Arrange: the resolver is registered as transient, so each subscription run gets a new
        // one - the answers must outlive it.
        var ardResolverMock = CreateArdResolverMock(OriginalVersionLanguageLookup.FromLanguage("swe"));

        // Act
        await CreateResolver(ardResolverMock.Object).TryGetOriginalVersionLanguageAsync(ArdUrl, CancellationToken.None);
        var result = await CreateResolver(ardResolverMock.Object).TryGetOriginalVersionLanguageAsync(ArdUrl, CancellationToken.None);

        // Assert
        Assert.Equal("swe", result);
        ardResolverMock.Verify(x => x.LookUpOriginalVersionLanguageAsync(ArdUrl, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task TryGetOriginalVersionLanguageAsync_ShouldAskAgain_OnceAnAnswerWithoutLanguageHasExpired()
    {
        // Arrange: a freshly published entry may get its audio data later, so "no language" is only
        // kept for a day.
        var ardResolverMock = CreateArdResolverMock(OriginalVersionLanguageLookup.NotNamed);
        var resolver = CreateResolver(ardResolverMock.Object);
        await resolver.TryGetOriginalVersionLanguageAsync(ArdUrl, CancellationToken.None);

        // Act
        _clock.Advance(OriginalVersionLanguageCache.NotNamedLifetime + TimeSpan.FromMinutes(1));
        await resolver.TryGetOriginalVersionLanguageAsync(ArdUrl, CancellationToken.None);

        // Assert
        ardResolverMock.Verify(x => x.LookUpOriginalVersionLanguageAsync(ArdUrl, It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    private static Mock<IBroadcasterOriginalVersionLanguageResolver> CreateArdResolverMock(OriginalVersionLanguageLookup answer)
    {
        var mock = new Mock<IBroadcasterOriginalVersionLanguageResolver>();
        mock.Setup(x => x.CanResolve(It.IsAny<string>())).Returns(true);
        mock
            .Setup(x => x.LookUpOriginalVersionLanguageAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(answer);
        return mock;
    }

    private OriginalVersionLanguageResolver CreateResolver(params IBroadcasterOriginalVersionLanguageResolver[] broadcasterResolvers)
    {
        return new OriginalVersionLanguageResolver(
            new List<IBroadcasterOriginalVersionLanguageResolver>(broadcasterResolvers),
            _cache,
            new Mock<ILogger<OriginalVersionLanguageResolver>>().Object);
    }
}
