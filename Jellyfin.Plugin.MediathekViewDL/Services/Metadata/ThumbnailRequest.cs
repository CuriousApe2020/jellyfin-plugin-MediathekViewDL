namespace Jellyfin.Plugin.MediathekViewDL.Services.Metadata;

/// <summary>
/// Asks for the broadcaster's preview image of an item to be stored next to its video.
/// </summary>
/// <param name="WebsiteUrl">The item's page in the broadcaster's Mediathek (MediathekView's "url_website").</param>
/// <param name="VideoPath">The path of the video (or .strm) file the image belongs to.</param>
public record ThumbnailRequest(string WebsiteUrl, string VideoPath);
