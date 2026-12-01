using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.Protected;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class ArdOriginalVersionLanguageResolverTests
{
    [Theory]
    [InlineData("https://www.ardmediathek.de/video/Y3JpZDovL2Rhc2Vyc3RlLmRlL2FiYzEyMw", true)]
    [InlineData("https://WWW.ARDMEDIATHEK.DE/video/Y3JpZDovL2Rhc2Vyc3RlLmRlL2FiYzEyMw", true)]
    [InlineData("https://zdf.de/video/12345678901234567890", false)]
    [InlineData("https://www.arte.tv/de/videos/109067-000-A/some-title/", false)]
    public void CanResolve_ShouldMatchOnlyArdMediathekUrls(string url, bool expected)
    {
        var (resolver, _) = CreateResolver();

        Assert.Equal(expected, resolver.CanResolve(url));
    }

    [Theory]
    // MediathekViewWeb's own short-form UrlWebsite (no slug/publisher segments).
    [InlineData("https://www.ardmediathek.de/video/Y3JpZDovL2Rhc2Vyc3RlLmRlL2FiYzEyMw")]
    // The "pretty" browser URL - the crid is still the last path segment.
    [InlineData("https://www.ardmediathek.de/video/some-show/some-episode/das-erste/Y3JpZDovL2Rhc2Vyc3RlLmRlL2FiYzEyMw")]
    // Trailing slash and query string must not become part of the id.
    [InlineData("https://www.ardmediathek.de/video/some-show/some-episode/das-erste/Y3JpZDovL2Rhc2Vyc3RlLmRlL2FiYzEyMw/?devicetype=pc")]
    public async Task LookUpOriginalVersionLanguageAsync_ShouldUseLastPathSegmentAsItemId(string url)
    {
        HttpRequestMessage? capturedRequest = null;
        var (resolver, handlerMock) = CreateResolver();
        handlerMock
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .Returns((HttpRequestMessage req, CancellationToken _) =>
            {
                capturedRequest = req;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"ovLanguageCode\":\"eng\"}")
                });
            });

        var result = (await resolver.LookUpOriginalVersionLanguageAsync(url, CancellationToken.None)).Language;

        Assert.Equal("eng", result);
        Assert.NotNull(capturedRequest);
        Assert.Contains("Y3JpZDovL2Rhc2Vyc3RlLmRlL2FiYzEyMw", capturedRequest!.RequestUri!.ToString());
    }

    [Fact]
    public async Task LookUpOriginalVersionLanguageAsync_ShouldRequestTheMediaCollection()
    {
        HttpRequestMessage? capturedRequest = null;
        var (resolver, handlerMock) = CreateResolver();
        handlerMock
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .Returns((HttpRequestMessage req, CancellationToken _) =>
            {
                capturedRequest = req;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{}")
                });
            });

        await resolver.LookUpOriginalVersionLanguageAsync(
            "https://www.ardmediathek.de/video/Y3JpZDovL2Rhc2Vyc3RlLmRlL2FiYzEyMw",
            CancellationToken.None);

        // Without this parameter the page-gateway answers with page metadata only - no media
        // collection, and therefore no language to find.
        Assert.NotNull(capturedRequest);
        Assert.Contains("mcV6=true", capturedRequest!.RequestUri!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task LookUpOriginalVersionLanguageAsync_ShouldReadLanguageFromMediaCollection_WhenNoOvLanguageCodeExists()
    {
        // Shape confirmed against ARD's page-gateway:
        // widgets[].mediaCollection.embedded.streams[].media[].audios[] entries of
        // { "kind": ..., "languageCode": ... }.
        var (resolver, handlerMock) = CreateResolver();
        SetResponse(
            handlerMock,
            """
            {"widgets":[{"mediaCollection":{"embedded":{"streams":[
              {"kind":"main","media":[{"url":"https://example.invalid/de.mp4","audios":[{"kind":"standard","languageCode":"deu"}]}]},
              {"kind":"main","media":[{"url":"https://example.invalid/ov.mp4","audios":[{"kind":"standard","languageCode":"eng"}]}]}
            ]}}}]}
            """);

        var result = (await resolver.LookUpOriginalVersionLanguageAsync(
            "https://www.ardmediathek.de/video/Y3JpZDovL2Rhc2Vyc3RlLmRlL2FiYzEyMw",
            CancellationToken.None)).Language;

        Assert.Equal("eng", result);
    }

    [Fact]
    public async Task LookUpOriginalVersionLanguageAsync_ShouldPreferAnAudioTrackMarkedAsOriginalVersion()
    {
        var (resolver, handlerMock) = CreateResolver();
        SetResponse(
            handlerMock,
            """
            {"widgets":[{"mediaCollection":{"embedded":{"streams":[
              {"kind":"main","media":[{"audios":[{"kind":"standard","languageCode":"fra"}]}]},
              {"kind":"main","media":[{"audios":[{"kind":"original-version","languageCode":"nld"}]}]}
            ]}}}]}
            """);

        var result = (await resolver.LookUpOriginalVersionLanguageAsync(
            "https://www.ardmediathek.de/video/Y3JpZDovL2Rhc2Vyc3RlLmRlL2FiYzEyMw",
            CancellationToken.None)).Language;

        Assert.Equal("nld", result);
    }

    [Fact]
    public async Task LookUpOriginalVersionLanguageAsync_ShouldNormalizeTwoLetterAndLocaleCodes()
    {
        var (resolver, handlerMock) = CreateResolver();
        SetResponse(
            handlerMock,
            """{"widgets":[{"mediaCollection":{"embedded":{"streams":[{"media":[{"audios":[{"kind":"standard","languageCode":"en-GB"}]}]}]}}}]}""");

        var result = (await resolver.LookUpOriginalVersionLanguageAsync(
            "https://www.ardmediathek.de/video/Y3JpZDovL2Rhc2Vyc3RlLmRlL2FiYzEyMw",
            CancellationToken.None)).Language;

        Assert.Equal("eng", result);
    }

    [Fact]
    public async Task LookUpOriginalVersionLanguageAsync_ShouldFallBackToTheMediaCollection_WhenOvLanguageCodeIsUndetermined()
    {
        var (resolver, handlerMock) = CreateResolver();
        SetResponse(
            handlerMock,
            """{"ovLanguageCode":"und","widgets":[{"mediaCollection":{"embedded":{"streams":[{"media":[{"audios":[{"kind":"standard","languageCode":"eng"}]}]}]}}}]}""");

        var result = (await resolver.LookUpOriginalVersionLanguageAsync(
            "https://www.ardmediathek.de/video/Y3JpZDovL2Rhc2Vyc3RlLmRlL2FiYzEyMw",
            CancellationToken.None)).Language;

        Assert.Equal("eng", result);
    }

    [Fact]
    public async Task LookUpOriginalVersionLanguageAsync_ShouldReturnNull_WhenOnlyGermanAudioIsListed()
    {
        var (resolver, handlerMock) = CreateResolver();
        SetResponse(
            handlerMock,
            """
            {"widgets":[{"mediaCollection":{"embedded":{"streams":[
              {"kind":"main","media":[{"audios":[{"kind":"standard","languageCode":"deu"}]}]},
              {"kind":"audio-description","media":[{"audios":[{"kind":"audio-description","languageCode":"deu"}]}]}
            ]}}}]}
            """);

        var result = (await resolver.LookUpOriginalVersionLanguageAsync(
            "https://www.ardmediathek.de/video/Y3JpZDovL2Rhc2Vyc3RlLmRlL2FiYzEyMw",
            CancellationToken.None)).Language;

        Assert.Null(result);
    }

    [Fact]
    public async Task LookUpOriginalVersionLanguageAsync_ShouldIgnoreSubtitleLanguages()
    {
        var (resolver, handlerMock) = CreateResolver();
        SetResponse(
            handlerMock,
            """
            {"widgets":[{"mediaCollection":{"embedded":{
              "subtitles":[{"kind":"ebutt","languageCode":"eng","sources":[{"url":"https://example.invalid/sub.xml"}]}],
              "streams":[{"kind":"main","media":[{"audios":[{"kind":"standard","languageCode":"deu"}]}]}]
            }}}]}
            """);

        var result = (await resolver.LookUpOriginalVersionLanguageAsync(
            "https://www.ardmediathek.de/video/Y3JpZDovL2Rhc2Vyc3RlLmRlL2FiYzEyMw",
            CancellationToken.None)).Language;

        Assert.Null(result);
    }

    [Fact]
    public async Task LookUpOriginalVersionLanguageAsync_ShouldReturnNull_WhenArdReportsTheLiteralOvMarker()
    {
        // Real shape of an ONE/WDR original-version item ("Sherlock & Daughter ... (Originalversion)"):
        // ARD says the track is the original version, but never says in which language.
        var (resolver, handlerMock) = CreateResolver();
        SetResponse(
            handlerMock,
            """
            {"widgets":[{"mediaCollection":{"embedded":{
              "streams":[{"kind":"main","kindName":"Normal","videoLanguageCode":"","media":[
                {"url":"https://example.invalid/ov-1080.mp4","audios":[{"kind":"standard","languageCode":"ov"}]},
                {"url":"https://example.invalid/ov-720.mp4","audios":[{"kind":"standard","languageCode":"ov"}]}
              ]}],
              "subtitles":[{"kind":"normal","languageCode":"deu","sources":[]}]
            }}}]}
            """);

        var result = (await resolver.LookUpOriginalVersionLanguageAsync(
            "https://www.ardmediathek.de/video/Y3JpZDovL3dkci5kZS9CZWl0cmFnLXNvcGhvcmEtMmZiMDVmMGQ",
            CancellationToken.None)).Language;

        // Never "ov" - that is not a language code any player understands.
        Assert.Null(result);
    }

    private static void SetResponse(Mock<HttpMessageHandler> handlerMock, string json)
    {
        handlerMock
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json)
            });
    }

    [Fact]
    public async Task LookUpOriginalVersionLanguageAsync_ShouldReturnNull_WhenItemIdLooksTooShort()
    {
        var (resolver, _) = CreateResolver();

        var result = (await resolver.LookUpOriginalVersionLanguageAsync("https://www.ardmediathek.de/video/short", CancellationToken.None)).Language;

        Assert.Null(result);
    }

    [Fact]
    public async Task LookUpOriginalVersionLanguageAsync_ShouldReportGone_WhenTheBroadcasterAnswers404()
    {
        // Arrange: the broadcaster has taken the entry down while MediathekViewWeb still lists it.
        var (resolver, handlerMock) = CreateResolver();
        SetStatus(handlerMock, HttpStatusCode.NotFound);

        // Act
        var lookup = await resolver.LookUpOriginalVersionLanguageAsync(
            "https://www.ardmediathek.de/video/Y3JpZDovL2Rhc2Vyc3RlLmRlL2FiYzEyMw",
            CancellationToken.None);

        // Assert
        Assert.Equal(OriginalVersionLanguageOutcome.Gone, lookup.Outcome);
        Assert.Null(lookup.Language);
    }

    [Fact]
    public async Task LookUpOriginalVersionLanguageAsync_ShouldReportUnavailable_WhenTheBroadcasterFails()
    {
        // Arrange: a server error says nothing about the item, so the next run must ask again.
        var (resolver, handlerMock) = CreateResolver();
        SetStatus(handlerMock, HttpStatusCode.InternalServerError);

        // Act
        var lookup = await resolver.LookUpOriginalVersionLanguageAsync(
            "https://www.ardmediathek.de/video/Y3JpZDovL2Rhc2Vyc3RlLmRlL2FiYzEyMw",
            CancellationToken.None);

        // Assert
        Assert.Equal(OriginalVersionLanguageOutcome.Unavailable, lookup.Outcome);
        Assert.Null(lookup.Language);
    }

    [Fact]
    public async Task LookUpOriginalVersionLanguageAsync_ShouldFindOvLanguageCode_WhenNestedDeeplyInResponse()
    {
        var (resolver, handlerMock) = CreateResolver();
        handlerMock
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"widgets\":[{\"unrelated\":true},{\"mediaCollection\":{\"embedded\":{\"ovLanguageCode\":\"fra\"}}}]}")
            });

        var result = (await resolver.LookUpOriginalVersionLanguageAsync(
            "https://www.ardmediathek.de/video/Y3JpZDovL2Rhc2Vyc3RlLmRlL2FiYzEyMw",
            CancellationToken.None)).Language;

        Assert.Equal("fra", result);
    }

    private static void SetStatus(Mock<HttpMessageHandler> handlerMock, HttpStatusCode status)
    {
        handlerMock
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(status));
    }

    private static (ArdOriginalVersionLanguageResolver Resolver, Mock<HttpMessageHandler> HandlerMock) CreateResolver()
    {
        var handlerMock = new Mock<HttpMessageHandler>();
        handlerMock
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.NotFound));

        var httpClient = new HttpClient(handlerMock.Object);
        var logger = new Mock<ILogger<ArdOriginalVersionLanguageResolver>>();
        var resolver = new ArdOriginalVersionLanguageResolver(httpClient, logger.Object);

        return (resolver, handlerMock);
    }
}
