using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.Protected;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class ThumbnailServiceTests : IDisposable
{
    private static readonly Uri _pageUrl = new("https://www.zdf.de/video/shows/bares-fuer-rares-104/folge-221-100");

    private readonly string _directory;
    private readonly List<string> _requestedUrls = new();
    private readonly PluginConfiguration _configuration = new();
    private readonly Dictionary<string, (HttpStatusCode Status, string? ContentType, byte[] Body)> _responses = new(StringComparer.Ordinal);
    private readonly ThumbnailService _service;

    public ThumbnailServiceTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), $"thumbs_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_directory);

        var handler = new Mock<HttpMessageHandler>();
        handler
            .Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .Returns((HttpRequestMessage req, CancellationToken _) =>
            {
                var url = req.RequestUri!.ToString();
                _requestedUrls.Add(url);
                if (!_responses.TryGetValue(url, out var r))
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
                }

                var content = new ByteArrayContent(r.Body);
                if (r.ContentType is not null)
                {
                    content.Headers.ContentType = new MediaTypeHeaderValue(r.ContentType);
                }

                return Task.FromResult(new HttpResponseMessage(r.Status) { Content = content });
            });

        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(handler.Object, disposeHandler: false));
        var configProvider = new Mock<IConfigurationProvider>();
        configProvider.SetupGet(p => p.ConfigurationOrNull).Returns(_configuration);
        _service = new ThumbnailService(factory.Object, configProvider.Object, Mock.Of<ILogger<ThumbnailService>>());
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    private void Respond(string url, string? contentType, string body, HttpStatusCode status = HttpStatusCode.OK)
    {
        _responses[url] = (status, contentType, System.Text.Encoding.UTF8.GetBytes(body));
    }

    [Fact]
    public void FindImageUrl_ShouldReadOgImage()
    {
        // Arrange
        const string Html = """<html><head><meta property="og:image" content="https://www.zdf.de/assets/teddy~1280x720?cb=1&amp;x=2"></head></html>""";

        // Act
        var result = ThumbnailService.FindImageUrl(Html, _pageUrl);

        // Assert
        Assert.Equal("https://www.zdf.de/assets/teddy~1280x720?cb=1&x=2", result?.ToString());
    }

    [Fact]
    public void FindImageUrl_ShouldAcceptAttributesInAnyOrder()
    {
        // Arrange
        const string Html = """<meta content='https://api.ardmediathek.de/image-service/images/urn:ard:image:1?w=1280' property='og:image' />""";

        // Act
        var result = ThumbnailService.FindImageUrl(Html, _pageUrl);

        // Assert
        Assert.Equal("https://api.ardmediathek.de/image-service/images/urn:ard:image:1?w=1280", result?.ToString());
    }

    [Fact]
    public void FindImageUrl_ShouldFallBackToTwitterImage()
    {
        // Arrange
        const string Html = """<meta name="twitter:image" content="/assets/bild.jpg">""";

        // Act
        var result = ThumbnailService.FindImageUrl(Html, _pageUrl);

        // Assert: relative addresses are resolved against the page.
        Assert.Equal("https://www.zdf.de/assets/bild.jpg", result?.ToString());
    }

    [Fact]
    public void FindImageUrl_ShouldFallBackToJsonLdThumbnail()
    {
        // Arrange
        const string Html = """
            <script type="application/ld+json">
            {"@context":"https://schema.org","@type":"VideoObject","name":"Folge","thumbnailUrl":["https://api-cdn.arte.tv/img/v2/image/abc/1920x1080"]}
            </script>
            """;

        // Act
        var result = ThumbnailService.FindImageUrl(Html, _pageUrl);

        // Assert
        Assert.Equal("https://api-cdn.arte.tv/img/v2/image/abc/1920x1080", result?.ToString());
    }

    [Fact]
    public void FindImageUrl_ShouldReturnNull_WhenPageNamesNoImage()
    {
        // Arrange
        const string Html = """<html><head><meta property="og:title" content="Folge"></head></html>""";

        // Act
        var result = ThumbnailService.FindImageUrl(Html, _pageUrl);

        // Assert
        Assert.Null(result);
    }

    [Fact]
    public void FindImageUrl_ShouldSkipHttpImage_WhenHttpIsNotAllowed()
    {
        // Arrange
        const string Html = """
            <meta property="og:image" content="http://www.zdf.de/assets/a.jpg">
            <meta name="twitter:image" content="https://www.zdf.de/assets/b.jpg">
            """;

        // Act
        var withoutHttp = ThumbnailService.FindImageUrl(Html, _pageUrl);
        var withHttp = ThumbnailService.FindImageUrl(Html, _pageUrl, allowHttp: true);

        // Assert
        Assert.Equal("https://www.zdf.de/assets/b.jpg", withoutHttp?.ToString());
        Assert.Equal("http://www.zdf.de/assets/a.jpg", withHttp?.ToString());
    }

    [Fact]
    public void FindImageUrl_ShouldPreferVideoImageOverLogoInJsonLd()
    {
        // Arrange
        const string Html = """
            <script type="application/ld+json">
            {"@graph":[
              {"@type":"Organization","name":"ZDF","image":"https://www.zdf.de/logo.png"},
              {"@type":"VideoObject","name":"Folge","thumbnailUrl":"https://www.zdf.de/assets/folge.jpg"}
            ]}
            </script>
            """;

        // Act
        var result = ThumbnailService.FindImageUrl(Html, _pageUrl);

        // Assert
        Assert.Equal("https://www.zdf.de/assets/folge.jpg", result?.ToString());
    }

    [Fact]
    public async Task SaveThumbnailAsync_ShouldReturnFalse_OnUnexpectedErrors()
    {
        // Arrange: an exception type outside the usual network/file errors.
        var handler = new Mock<HttpMessageHandler>();
        handler
            .Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("boom"));
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(handler.Object, disposeHandler: false));
        var configProvider = new Mock<IConfigurationProvider>();
        configProvider.SetupGet(p => p.ConfigurationOrNull).Returns(_configuration);
        var service = new ThumbnailService(factory.Object, configProvider.Object, Mock.Of<ILogger<ThumbnailService>>());

        // Act
        var exception = await Record.ExceptionAsync(() => service.SaveThumbnailAsync(new ThumbnailRequest(_pageUrl.ToString(), Path.Combine(_directory, "Folge.mkv")), CancellationToken.None));

        // Assert
        Assert.Null(exception);
    }

    [Fact]
    public async Task SaveThumbnailAsync_ShouldRethrow_WhenCancelled()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        Respond(_pageUrl.ToString(), "text/html", """<meta property="og:image" content="https://www.zdf.de/assets/x.jpg">""");

        // Act
        var exception = await Record.ExceptionAsync(() => _service.SaveThumbnailAsync(new ThumbnailRequest(_pageUrl.ToString(), Path.Combine(_directory, "Folge.mkv")), cts.Token));

        // Assert
        Assert.IsAssignableFrom<OperationCanceledException>(exception);
    }

    [Theory]
    [InlineData("image/jpeg", "https://x.de/a", ".jpg")]
    [InlineData("image/png", "https://x.de/a", ".png")]
    [InlineData("image/webp", "https://x.de/a", ".webp")]
    [InlineData(null, "https://x.de/a.jpeg", ".jpg")]
    [InlineData("application/octet-stream", "https://x.de/a.png", ".png")]
    [InlineData("text/html", "https://x.de/a.jpg", null)]
    [InlineData("image/svg+xml", "https://x.de/a.svg", null)]
    public void GetExtension_ShouldMapImageTypes(string? contentType, string url, string? expected)
    {
        // Arrange / Act
        var result = ThumbnailService.GetExtension(contentType, new Uri(url));

        // Assert
        Assert.Equal(expected, result);
    }

    [Fact]
    public async Task SaveThumbnailAsync_ShouldStoreImageNextToVideo()
    {
        // Arrange
        var videoPath = Path.Combine(_directory, "S2026E221 - Folge.mkv");
        Respond(_pageUrl.ToString(), "text/html", """<meta property="og:image" content="https://www.zdf.de/assets/teddy.jpg">""");
        Respond("https://www.zdf.de/assets/teddy.jpg", "image/jpeg", "JPEG");

        // Act
        var stored = await _service.SaveThumbnailAsync(new ThumbnailRequest(_pageUrl.ToString(), videoPath), CancellationToken.None);

        // Assert
        var thumb = Path.Combine(_directory, "S2026E221 - Folge-thumb.jpg");
        Assert.True(stored);
        Assert.Equal("JPEG", await File.ReadAllTextAsync(thumb));
        Assert.False(File.Exists(thumb + ".mvdl-tmp"));
    }

    [Fact]
    public async Task SaveThumbnailAsync_ShouldUseContentTypeForExtension()
    {
        // Arrange
        var videoPath = Path.Combine(_directory, "Film.mkv");
        Respond(_pageUrl.ToString(), "text/html", """<meta property="og:image" content="https://www.zdf.de/assets/bild">""");
        Respond("https://www.zdf.de/assets/bild", "image/webp", "WEBP");

        // Act
        await _service.SaveThumbnailAsync(new ThumbnailRequest(_pageUrl.ToString(), videoPath), CancellationToken.None);

        // Assert
        Assert.True(File.Exists(Path.Combine(_directory, "Film-thumb.webp")));
    }

    [Fact]
    public async Task SaveThumbnailAsync_ShouldNotTouchNetwork_WhenAThumbnailExists()
    {
        // Arrange
        var videoPath = Path.Combine(_directory, "Folge.mkv");
        await File.WriteAllTextAsync(Path.Combine(_directory, "Folge-thumb.png"), "OLD");

        // Act
        var stored = await _service.SaveThumbnailAsync(new ThumbnailRequest(_pageUrl.ToString(), videoPath), CancellationToken.None);

        // Assert
        Assert.False(stored);
        Assert.Empty(_requestedUrls);
    }

    [Fact]
    public async Task SaveThumbnailAsync_ShouldStoreNothing_WhenPageFails()
    {
        // Arrange
        var videoPath = Path.Combine(_directory, "Folge.mkv");
        Respond(_pageUrl.ToString(), "text/html", "gone", HttpStatusCode.NotFound);

        // Act
        var stored = await _service.SaveThumbnailAsync(new ThumbnailRequest(_pageUrl.ToString(), videoPath), CancellationToken.None);

        // Assert
        Assert.False(stored);
        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Fact]
    public async Task SaveThumbnailAsync_ShouldStoreNothing_WhenImageIsNoImage()
    {
        // Arrange
        var videoPath = Path.Combine(_directory, "Folge.mkv");
        Respond(_pageUrl.ToString(), "text/html", """<meta property="og:image" content="https://www.zdf.de/assets/x.jpg">""");
        Respond("https://www.zdf.de/assets/x.jpg", "text/html", "<html>error</html>");

        // Act
        var stored = await _service.SaveThumbnailAsync(new ThumbnailRequest(_pageUrl.ToString(), videoPath), CancellationToken.None);

        // Assert
        Assert.False(stored);
        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Fact]
    public async Task SaveThumbnailAsync_ShouldSkipHttpPage_UnlessHttpIsAllowed()
    {
        // Arrange
        var videoPath = Path.Combine(_directory, "Folge.mkv");

        // Act
        var stored = await _service.SaveThumbnailAsync(new ThumbnailRequest("http://www.zdf.de/video/folge", videoPath), CancellationToken.None);

        // Assert
        Assert.False(stored);
        Assert.Empty(_requestedUrls);
    }

    [Fact]
    public async Task FindImageAsync_ShouldReturnTheImageNamedOnThePage_WithoutDownloadingIt()
    {
        // Arrange
        Respond("https://www.zdf.de/filme/eternal-100.html", "text/html", """<meta property="og:image" content="https://www.zdf.de/assets/eternal~1280x720">""");

        // Act
        var image = await _service.FindImageAsync("https://www.zdf.de/filme/eternal-100.html", CancellationToken.None);

        // Assert
        Assert.Equal("https://www.zdf.de/assets/eternal~1280x720", image?.AbsoluteUri);
        Assert.DoesNotContain("https://www.zdf.de/assets/eternal~1280x720", _requestedUrls);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("https://www.zdf.de/gibt-es-nicht.html")]
    public async Task FindImageAsync_ShouldReturnNull_WithoutAPageOrImage(string? page)
    {
        // Act
        var image = await _service.FindImageAsync(page, CancellationToken.None);

        // Assert
        Assert.Null(image);
    }
}
