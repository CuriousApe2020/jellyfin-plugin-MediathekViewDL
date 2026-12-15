using System;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Providers;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class MediathekImageProviderTests
{
    private const string Page = "https://www.zdf.de/filme/eternal-100.html";
    private const string Image = "https://www.zdf.de/assets/eternal~1280x720";

    private readonly Mock<IMediathekMetadataResolver> _resolverMock = new();
    private readonly Mock<IThumbnailService> _thumbnailMock = new();
    private readonly MediathekImageProvider _provider;

    public MediathekImageProviderTests()
    {
        _resolverMock
            .Setup(r => r.ResolveItemAsync(It.IsAny<MediathekItemLookup>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MediathekItemMetadata { Id = "1", Name = "Eternal", OriginalTitle = "Eternal", WebsiteUrl = Page });
        _thumbnailMock.Setup(t => t.FindImageAsync(Page, It.IsAny<CancellationToken>())).ReturnsAsync(new Uri(Image));
        _provider = new MediathekImageProvider(_resolverMock.Object, _thumbnailMock.Object, Mock.Of<IHttpClientFactory>(), Mock.Of<ILogger<MediathekImageProvider>>());
    }

    [Fact]
    public async Task GetImages_ShouldOfferTheBroadcasterImage_AsTheEpisodeImage()
    {
        // Arrange
        var episode = new Episode { Name = "Zerrissen", Path = "/media/Serien/Tatort/Staffel 2/S02E05 - Zerrissen.mkv", ParentIndexNumber = 2, IndexNumber = 5 };

        // Act
        var images = (await _provider.GetImages(episode, CancellationToken.None)).ToList();

        // Assert
        var image = Assert.Single(images);
        Assert.Equal((ImageType.Primary, Image, "MediathekViewWeb"), (image.Type, image.Url, image.ProviderName));
        _resolverMock.Verify(r => r.ResolveItemAsync(It.Is<MediathekItemLookup>(l => l.IsEpisode && l.SeasonNumber == 2 && l.EpisodeNumber == 5 && l.SeriesTopic == "Tatort"), It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task GetImages_ShouldOfferTheWidePicturesOfAFilm()
    {
        // Arrange
        var movie = new Movie { Name = "Eternal", Path = "/media/Filme/Eternal/Eternal.mkv" };

        // Act
        var images = (await _provider.GetImages(movie, CancellationToken.None)).ToList();

        // Assert
        Assert.Equal(new[] { ImageType.Thumb, ImageType.Backdrop }, images.Select(i => i.Type));
    }

    [Fact]
    public async Task GetImages_ShouldOfferNothing_WhenTheProgrammeIsNotFound()
    {
        // Arrange
        _resolverMock
            .Setup(r => r.ResolveItemAsync(It.IsAny<MediathekItemLookup>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((MediathekItemMetadata?)null);

        // Act
        var images = await _provider.GetImages(new Movie { Name = "Unbekannt", Path = "/media/Filme/X/X.mkv" }, CancellationToken.None);

        // Assert
        Assert.Empty(images);
    }
}
