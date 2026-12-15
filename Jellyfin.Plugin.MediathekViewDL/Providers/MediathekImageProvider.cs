using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Providers;

/// <summary>
/// Offers the broadcaster's preview image of an episode or film as an image (Jellyfin: library
/// settings, image fetchers). MediathekViewWeb itself has no images: the programme is identified like
/// the metadata provider does it, and the image named on its page on the broadcaster's website is
/// offered - the same one a download stores as "-thumb.jpg". Pages of programmes no longer offered
/// are often gone, then there is no image.
/// </summary>
public class MediathekImageProvider : IRemoteImageProvider, IHasOrder
{
    private readonly IMediathekMetadataResolver _resolver;
    private readonly IThumbnailService _thumbnailService;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<MediathekImageProvider> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="MediathekImageProvider"/> class.
    /// </summary>
    /// <param name="resolver">Identifies the programme.</param>
    /// <param name="thumbnailService">Reads the image address from the broadcaster's page.</param>
    /// <param name="httpClientFactory">The HTTP client factory.</param>
    /// <param name="logger">The logger.</param>
    public MediathekImageProvider(IMediathekMetadataResolver resolver, IThumbnailService thumbnailService, IHttpClientFactory httpClientFactory, ILogger<MediathekImageProvider> logger)
    {
        _resolver = resolver;
        _thumbnailService = thumbnailService;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => MediathekProviderConstants.ProviderName;

    /// <inheritdoc />
    public int Order => 100;

    /// <inheritdoc />
    public bool Supports(BaseItem item) => item is Episode or Movie;

    /// <inheritdoc />
    public IEnumerable<ImageType> GetSupportedImages(BaseItem item) => item switch
    {
        // A broadcaster image is a wide still: the episode image, for a film the wide pictures.
        Episode => [ImageType.Primary],
        Movie => [ImageType.Thumb, ImageType.Backdrop],
        _ => [],
    };

    /// <inheritdoc />
    public async Task<IEnumerable<RemoteImageInfo>> GetImages(BaseItem item, CancellationToken cancellationToken)
    {
        var lookup = CreateLookup(item);
        if (lookup is null)
        {
            return [];
        }

        var metadata = await _resolver.ResolveItemAsync(lookup, cancellationToken).ConfigureAwait(false);
        var image = await _thumbnailService.FindImageAsync(metadata?.WebsiteUrl, cancellationToken).ConfigureAwait(false);
        _logger.LogDebug("Preview image for {Path}: page {Page}, image {Image}", item.Path, metadata?.WebsiteUrl, image);
        if (image is null)
        {
            return [];
        }

        return GetSupportedImages(item)
            .Select(type => new RemoteImageInfo
            {
                ProviderName = Name,
                Url = image.AbsoluteUri,
                Type = type,
                Language = MediathekProviderConstants.ResultLanguage,
            })
            .ToList();
    }

    /// <inheritdoc />
    public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
    {
        return _httpClientFactory.CreateClient(ThumbnailService.HttpClientName).GetAsync(url, cancellationToken);
    }

    /// <summary>
    /// The lookup for an item, as the metadata providers build it.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <returns>The lookup, or null for anything but an episode or film.</returns>
    internal static MediathekItemLookup? CreateLookup(BaseItem item)
    {
        var providerIds = MediathekProviderHelper.Copy(item.ProviderIds);
        var allowSearch = !MediathekProviderHelper.HasForeignProviderId(providerIds);
        return item switch
        {
            Episode episode => new MediathekItemLookup
            {
                Path = episode.Path,
                Name = episode.Name,
                SeasonNumber = episode.ParentIndexNumber,
                EpisodeNumber = episode.IndexNumber,
                IsEpisode = true,
                SeriesTopic = episode.Series?.GetProviderId(MediathekProviderConstants.TopicKey) is { Length: > 0 } topic
                    ? topic
                    : MediathekMetadataResolver.GetSeriesFolderName(episode.Path),
                ProviderIds = providerIds,
                AllowSearch = allowSearch,
            },
            Movie movie => new MediathekItemLookup
            {
                Path = movie.Path,
                Name = movie.Name,
                IsEpisode = false,
                ProviderIds = providerIds,
                AllowSearch = allowSearch,
            },
            _ => null,
        };
    }
}
