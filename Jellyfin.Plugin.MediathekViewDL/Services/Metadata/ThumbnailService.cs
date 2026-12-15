using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Metadata;

/// <summary>
/// Default implementation of <see cref="IThumbnailService"/>. Works for every broadcaster whose
/// Mediathek page names a preview image the way link previews read it: "og:image" first, then
/// "twitter:image", then a "thumbnailUrl"/"image" in the page's JSON-LD.
/// </summary>
public partial class ThumbnailService : IThumbnailService
{
    /// <summary>
    /// The name of the <see cref="HttpClient"/> this service asks the factory for.
    /// </summary>
    public const string HttpClientName = "MediathekViewDLFork.Thumbnail";

    /// <summary>
    /// The image file extensions Jellyfin reads as "-thumb" image, in the order they are looked for.
    /// </summary>
    internal static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".webp"];

    // A Mediathek page is a few hundred KB; anything far beyond that is not the page we want.
    private const int MaxPageBytes = 4 * 1024 * 1024;
    private const long MaxImageBytes = 15 * 1024 * 1024;

    // Some broadcaster sites answer plain HTTP clients with a stripped page without meta tags.
    private const string BrowserUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0.0.0 Safari/537.36";

    private static readonly TimeSpan _regexTimeout = TimeSpan.FromSeconds(1);

    // schema.org types whose image is the picture of the broadcast itself.
    private static readonly HashSet<string> _mediaTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "VideoObject", "TVEpisode", "Episode", "Clip", "Movie", "TVSeason", "TVSeries", "BroadcastEvent", "CreativeWork"
    };

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfigurationProvider _configurationProvider;
    private readonly ILogger<ThumbnailService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ThumbnailService"/> class.
    /// </summary>
    /// <param name="httpClientFactory">The HTTP client factory.</param>
    /// <param name="configurationProvider">The configuration provider (for "allow HTTP").</param>
    /// <param name="logger">The logger.</param>
    public ThumbnailService(IHttpClientFactory httpClientFactory, IConfigurationProvider configurationProvider, ILogger<ThumbnailService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _configurationProvider = configurationProvider;
        _logger = logger;
    }

    /// <summary>
    /// Gets the path of an image that already stands next to the video as its "-thumb" image.
    /// </summary>
    /// <param name="videoPath">The video path.</param>
    /// <returns>The image path, or null if there is none.</returns>
    public static string? FindExistingThumbnail(string videoPath)
    {
        var basePath = Path.ChangeExtension(videoPath, null) + "-thumb";
        return ImageExtensions.Select(ext => basePath + ext).FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// Finds the preview image named in a Mediathek page.
    /// </summary>
    /// <param name="html">The page HTML.</param>
    /// <param name="pageUrl">The page address, to resolve relative image addresses against.</param>
    /// <param name="allowHttp">Whether plain-HTTP image addresses may be used; if not, they are
    /// passed over in favour of the next candidate.</param>
    /// <returns>The absolute image address, or null if the page names none.</returns>
    public static Uri? FindImageUrl(string html, Uri pageUrl, bool allowHttp = false)
    {
        var candidates = new List<string>();
        foreach (var key in new[] { "og:image:secure_url", "og:image", "og:image:url", "twitter:image", "twitter:image:src" })
        {
            candidates.AddRange(FindMetaContents(html, key));
        }

        candidates.AddRange(FindJsonLdImages(html));

        foreach (var candidate in candidates)
        {
            var decoded = WebUtility.HtmlDecode(candidate).Trim();
            if (decoded.Length > 0
                && Uri.TryCreate(pageUrl, decoded, out var url)
                && (url.Scheme == Uri.UriSchemeHttps || (allowHttp && url.Scheme == Uri.UriSchemeHttp)))
            {
                return url;
            }
        }

        return null;
    }

    /// <summary>
    /// Picks the file extension for an image from its content type, falling back to its address.
    /// </summary>
    /// <param name="contentType">The response's content type.</param>
    /// <param name="imageUrl">The image address.</param>
    /// <returns>The extension (".jpg", ".png", ".webp"), or null if it is no image Jellyfin reads.</returns>
    internal static string? GetExtension(string? contentType, Uri imageUrl)
    {
        switch (contentType?.ToLowerInvariant())
        {
            case "image/jpeg":
            case "image/jpg":
            case "image/pjpeg":
                return ".jpg";
            case "image/png":
                return ".png";
            case "image/webp":
                return ".webp";
            case null:
            case "":
            case "application/octet-stream":
                var ext = Path.GetExtension(imageUrl.AbsolutePath).ToLowerInvariant();
                return ext switch
                {
                    ".jpg" or ".jpeg" => ".jpg",
                    ".png" or ".webp" => ext,
                    _ => null
                };
            default:
                return null;
        }
    }

    /// <inheritdoc />
    public async Task<bool> SaveThumbnailAsync(ThumbnailRequest request, CancellationToken cancellationToken)
    {
        if (FindExistingThumbnail(request.VideoPath) is not null)
        {
            return false;
        }

        if (!Uri.TryCreate(request.WebsiteUrl, UriKind.Absolute, out var pageUrl) || !IsAllowed(pageUrl))
        {
            _logger.LogDebug("No usable Mediathek page for a preview image of '{Video}' ('{Url}').", request.VideoPath, request.WebsiteUrl);
            return false;
        }

        try
        {
            var client = _httpClientFactory.CreateClient(HttpClientName);
            var html = await GetPageAsync(client, pageUrl, cancellationToken).ConfigureAwait(false);
            if (html is null)
            {
                return false;
            }

            var imageUrl = FindImageUrl(html, pageUrl, _configurationProvider.ConfigurationOrNull?.Network.AllowHttp ?? false);
            if (imageUrl is null || !IsAllowed(imageUrl))
            {
                _logger.LogInformation("The Mediathek page '{Url}' names no preview image.", pageUrl);
                return false;
            }

            return await DownloadImageAsync(client, imageUrl, request.VideoPath, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // A missing image must never cost the download itself - whatever went wrong (network,
            // file system, a regex timeout on an odd page, a malformed address).
            _logger.LogWarning(ex, "Could not store the preview image for '{Video}' from '{Url}'.", request.VideoPath, pageUrl);
            return false;
        }
    }

    /// <inheritdoc />
    public async Task<Uri?> FindImageAsync(string? websiteUrl, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(websiteUrl, UriKind.Absolute, out var pageUrl) || !IsAllowed(pageUrl))
        {
            return null;
        }

        try
        {
            var client = _httpClientFactory.CreateClient(HttpClientName);
            var html = await GetPageAsync(client, pageUrl, cancellationToken).ConfigureAwait(false);
            var imageUrl = html is null ? null : FindImageUrl(html, pageUrl, _configurationProvider.ConfigurationOrNull?.Network.AllowHttp ?? false);
            return imageUrl is not null && IsAllowed(imageUrl) ? imageUrl : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not read the preview image of '{Url}'.", pageUrl);
            return null;
        }
    }

    private static IEnumerable<string> FindMetaContents(string html, string key)
    {
        foreach (Match tag in MetaTag().Matches(html))
        {
            var attributes = tag.Value;
            var name = AttributeValue(attributes, "property") ?? AttributeValue(attributes, "name");
            if (string.Equals(name, key, StringComparison.OrdinalIgnoreCase))
            {
                var content = AttributeValue(attributes, "content");
                if (!string.IsNullOrWhiteSpace(content))
                {
                    yield return content;
                }
            }
        }
    }

    private static string? AttributeValue(string tag, string attribute)
    {
        var match = Regex.Match(
            tag,
            $@"\s{Regex.Escape(attribute)}\s*=\s*(?:""(?<v>[^""]*)""|'(?<v>[^']*)'|(?<v>[^\s>]+))",
            RegexOptions.IgnoreCase,
            _regexTimeout);
        return match.Success ? match.Groups["v"].Value : null;
    }

    private static List<string> FindJsonLdImages(string html)
    {
        // Images of the video/episode itself come first; an "image" of anything else on the page
        // (the broadcaster as Organization, a presenter as Person) only if nothing better exists.
        var preferred = new List<string>();
        var others = new List<string>();
        foreach (Match script in JsonLdScript().Matches(html))
        {
            try
            {
                using var doc = JsonDocument.Parse(script.Groups["json"].Value);
                CollectJsonLdImages(doc.RootElement, preferred, others);
            }
            catch (JsonException)
            {
                // Not every page's JSON-LD is valid JSON; the meta tags above are the main source anyway.
            }
        }

        preferred.AddRange(others);
        return preferred;
    }

    private static void CollectJsonLdImages(JsonElement element, List<string> preferred, List<string> others)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var child in element.EnumerateArray())
                {
                    CollectJsonLdImages(child, preferred, others);
                }

                break;
            case JsonValueKind.Object:
                var target = IsMediaObject(element) ? preferred : others;
                foreach (var property in element.EnumerateObject())
                {
                    if (property.NameEquals("thumbnailUrl") || property.NameEquals("image"))
                    {
                        AddImageValue(property.Value, target);
                    }
                    else if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                    {
                        CollectJsonLdImages(property.Value, preferred, others);
                    }
                }

                break;
        }
    }

    private static bool IsMediaObject(JsonElement element)
    {
        if (!element.TryGetProperty("@type", out var type))
        {
            return false;
        }

        var types = type.ValueKind switch
        {
            JsonValueKind.String => new[] { type.GetString() },
            JsonValueKind.Array => type.EnumerateArray().Where(t => t.ValueKind == JsonValueKind.String).Select(t => t.GetString()).ToArray(),
            _ => Array.Empty<string?>()
        };

        return types.Any(t => t is not null && _mediaTypes.Contains(t));
    }

    private static void AddImageValue(JsonElement value, List<string> results)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                results.Add(value.GetString()!);
                break;
            case JsonValueKind.Array:
                foreach (var child in value.EnumerateArray())
                {
                    AddImageValue(child, results);
                }

                break;
            case JsonValueKind.Object:
                if (value.TryGetProperty("url", out var url) && url.ValueKind == JsonValueKind.String)
                {
                    results.Add(url.GetString()!);
                }

                break;
        }
    }

    private bool IsAllowed(Uri url)
    {
        if (url.Scheme == Uri.UriSchemeHttps)
        {
            return true;
        }

        return url.Scheme == Uri.UriSchemeHttp && (_configurationProvider.ConfigurationOrNull?.Network.AllowHttp ?? false);
    }

    private async Task<string?> GetPageAsync(HttpClient client, Uri pageUrl, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, pageUrl);
        request.Headers.UserAgent.ParseAdd(BrowserUserAgent);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html"));
        request.Headers.AcceptLanguage.Add(new StringWithQualityHeaderValue("de-DE"));

        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            _logger.LogInformation("The Mediathek page '{Url}' answered {Status}; no preview image.", pageUrl, response.StatusCode);
            return null;
        }

        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            var buffer = new byte[MaxPageBytes];
            var total = 0;
            int read;
            while (total < buffer.Length && (read = await stream.ReadAsync(buffer.AsMemory(total), cancellationToken).ConfigureAwait(false)) > 0)
            {
                total += read;
            }

            return Encoding.UTF8.GetString(buffer, 0, total);
        }
    }

    private async Task<bool> DownloadImageAsync(HttpClient client, Uri imageUrl, string videoPath, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, imageUrl);
        request.Headers.UserAgent.ParseAdd(BrowserUserAgent);

        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            _logger.LogInformation("The preview image '{Url}' answered {Status}.", imageUrl, response.StatusCode);
            return false;
        }

        var extension = GetExtension(response.Content.Headers.ContentType?.MediaType, imageUrl);
        if (extension is null)
        {
            _logger.LogInformation("The preview image '{Url}' is no JPEG, PNG or WebP ('{Type}').", imageUrl, response.Content.Headers.ContentType?.MediaType);
            return false;
        }

        if (response.Content.Headers.ContentLength > MaxImageBytes)
        {
            _logger.LogInformation("The preview image '{Url}' is too large ({Bytes} bytes).", imageUrl, response.Content.Headers.ContentLength);
            return false;
        }

        var target = Path.ChangeExtension(videoPath, null) + "-thumb" + extension;
        var temp = target + ".mvdl-tmp"; // the plugin's usual marker for unfinished files
        try
        {
            var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (source.ConfigureAwait(false))
            {
                var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None);
                await using (file.ConfigureAwait(false))
                {
                    var buffer = new byte[81920];
                    long total = 0;
                    int read;
                    while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        total += read;
                        if (total > MaxImageBytes)
                        {
                            _logger.LogInformation("The preview image '{Url}' is too large.", imageUrl);
                            return false;
                        }

                        await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    }

                    if (total == 0)
                    {
                        return false;
                    }
                }
            }

            File.Move(temp, target, overwrite: false);
            _logger.LogInformation("Stored the preview image for '{Video}' from '{Url}'.", videoPath, imageUrl);
            return true;
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    [GeneratedRegex(@"<meta\b[^>]*>", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex MetaTag();

    [GeneratedRegex(@"<script\b[^>]*type\s*=\s*[""']application/ld\+json[""'][^>]*>(?<json>.*?)</script>", RegexOptions.IgnoreCase | RegexOptions.Singleline, 1000)]
    private static partial Regex JsonLdScript();
}
