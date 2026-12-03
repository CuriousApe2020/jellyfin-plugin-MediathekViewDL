using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.Protected;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class ArdSubtitleTrackReaderTests
{
    private const string Sub = "https://api.ardmediathek.de/player-service/subtitle";

    [Fact]
    public void ParseSubtitleTracks_ShouldReadEveryKind_AndPreferWebVtt()
    {
        // Arrange: the kinds seen in real page-gateway answers.
        var json = """
            {"widgets":[{"mediaCollection":{"embedded":{
              "subtitles":[
                {"kind":"normal","languageCode":"deu","sources":[{"url":"SUB/ebutt/urn:ard:subtitle:a1"},{"url":"SUB/webvtt/urn:ard:subtitle:a1.vtt"}]},
                {"kind":"closed-captions","languageCode":"deu","sources":[{"url":"SUB/webvtt/urn:ard:subtitle:b2.vtt"}]},
                {"kind":"forced","languageCode":"de","sources":[{"url":"SUB/ebutt/urn:ard:subtitle:c3"}]},
                {"kind":"normal","languageCode":"xx-unknown","sources":[]}
              ]}}}]}
            """.Replace("SUB", Sub, System.StringComparison.Ordinal);

        // Act
        var tracks = ArdSubtitleTrackReader.ParseSubtitleTracks(json);

        // Assert
        Assert.Equal(new[] { "deu", "deu.sdh", "deu.forced" }, tracks.Select(t => t.FileNameTag));
        Assert.Equal($"{Sub}/webvtt/urn:ard:subtitle:a1.vtt", tracks[0].Url);
        Assert.Equal(".vtt", tracks[0].Extension);
        Assert.Equal(".ttml", tracks[2].Extension);
    }

    [Fact]
    public async Task GetSubtitleTracksAsync_ShouldNotAskArd_ForAnotherBroadcastersPage()
    {
        // Arrange
        var handlerMock = new Mock<HttpMessageHandler>();
        var reader = new ArdSubtitleTrackReader(new HttpClient(handlerMock.Object), Mock.Of<ILogger<ArdSubtitleTrackReader>>());

        // Act
        var tracks = await reader.GetSubtitleTracksAsync("https://www.zdf.de/filme/some-film-100.html", CancellationToken.None);

        // Assert
        Assert.Empty(tracks);
        handlerMock.Protected().Verify(
            "SendAsync",
            Times.Never(),
            ItExpr.IsAny<HttpRequestMessage>(),
            ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task GetSubtitleTracksAsync_ShouldAskThePageGatewayWithTheItemId()
    {
        // Arrange
        HttpRequestMessage? captured = null;
        var handlerMock = new Mock<HttpMessageHandler>();
        handlerMock
            .Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .Returns((HttpRequestMessage req, CancellationToken _) =>
            {
                captured = req;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($$"""{"subtitles":[{"kind":"forced","languageCode":"deu","sources":[{"url":"{{Sub}}/webvtt/urn:ard:subtitle:c3.vtt"}]}]}""")
                });
            });
        var reader = new ArdSubtitleTrackReader(new HttpClient(handlerMock.Object), Mock.Of<ILogger<ArdSubtitleTrackReader>>());
        const string Page = "https://www.ardmediathek.de/video/das-milliarden-dollar-gehirn/arte/Y3JpZDovL2FydGUudHYvcHVibGljYXRpb24vMTM0NDM5LTAwMC1B";

        // Act
        var tracks = await reader.GetSubtitleTracksAsync(Page, CancellationToken.None);

        // Assert
        Assert.True(Assert.Single(tracks).IsForced);
        Assert.Contains("/page-gateway/pages/ard/item/Y3JpZDovL2FydGUudHYvcHVibGljYXRpb24vMTM0NDM5LTAwMC1B", captured!.RequestUri!.AbsoluteUri);
    }
}
