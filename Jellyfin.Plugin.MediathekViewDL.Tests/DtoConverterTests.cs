using System.Linq;
using MediathekView.Api.Converters;
using MediathekView.Api.External.Models;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class DtoConverterTests
{
    [Fact]
    public void ToDto_ShouldDropExplicitPort80_WhenUpgradingToHttps()
    {
        // Arrange: MediathekView lists some ZDF/NDR files with an explicit ":80". Keeping that port
        // after switching to https produced "https://host:80/...", which no server answers - the
        // TLS handshake fails with "Cannot determine the frame size or a corrupted frame".
        var item = new ResultItem
        {
            UrlVideo = "http://tvdlzdf-a.akamaihd.net:80/mp4/zdf/video_808k_p11v17.mp4"
        };

        // Act
        var dto = item.ToDto(upgradeToHttps: true);

        // Assert
        Assert.Equal("https://tvdlzdf-a.akamaihd.net/mp4/zdf/video_808k_p11v17.mp4", dto.VideoUrls.Single().Url);
    }

    [Fact]
    public void ToDto_ShouldKeepOtherExplicitPorts_WhenUpgradingToHttps()
    {
        // Arrange: only the http default port is meaningless after the switch; any other port was
        // chosen on purpose and is left alone.
        var item = new ResultItem { UrlVideo = "http://example.org:8080/video.mp4" };

        // Act
        var dto = item.ToDto(upgradeToHttps: true);

        // Assert
        Assert.Equal("https://example.org:8080/video.mp4", dto.VideoUrls.Single().Url);
    }

    [Fact]
    public void ToDto_ShouldUpgradePlainHttpUrl_WhenNoPortIsGiven()
    {
        // Arrange
        var item = new ResultItem { UrlVideoHd = "http://example.org/video.mp4" };

        // Act
        var dto = item.ToDto(upgradeToHttps: true);

        // Assert
        Assert.Equal("https://example.org/video.mp4", dto.VideoUrls.Single().Url);
    }

    [Fact]
    public void ToDto_ShouldLeaveUrlUnchanged_WhenUpgradeIsDisabled()
    {
        // Arrange: with http allowed, the explicit ":80" is valid as it stands.
        var item = new ResultItem { UrlVideoLow = "http://tvdlzdf-a.akamaihd.net:80/video.mp4" };

        // Act
        var dto = item.ToDto(upgradeToHttps: false);

        // Assert
        Assert.Equal("http://tvdlzdf-a.akamaihd.net:80/video.mp4", dto.VideoUrls.Single().Url);
    }
}
