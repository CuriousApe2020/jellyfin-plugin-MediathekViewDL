using System.Collections.Generic;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;

/// <summary>
/// Represents a unit of work for the download manager.
/// </summary>
public class DownloadJob
{
    private readonly VideoInfo _itemInfo = null!;

    /// <summary>
    /// Gets the unique identifier of the MediathekView result item.
    /// Used for tracking processed items.
    /// </summary>
    public string ItemId { get; init; } = string.Empty;

    /// <summary>
    /// Gets the collection of download items associated with this job.
    /// </summary>
    public HashSet<DownloadItem> DownloadItems { get; } = new();

    /// <summary>
    /// Gets the Item Info of the Mainvideo for the Download Job.
    /// </summary>
    public required VideoInfo ItemInfo { get => _itemInfo; init => _itemInfo = value with { }; }

    /// <summary>
    /// Gets or sets the title of the video/content. Used primarily for logging.
    /// </summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the NFO metadata to be created for this item, if applicable.
    /// </summary>
    public NfoDTO? NfoMetadata { get; set; }

    /// <summary>
    /// Gets or sets the broadcaster's preview image to store next to the video, if wanted.
    /// </summary>
    public ThumbnailRequest? Thumbnail { get; set; }

    /// <summary>
    /// Gets or sets the media metadata that should be embedded into the resulting
    /// media files (matroska container via ffmpeg / .strm comment).
    /// </summary>
    public MediaMetadata? MediaMetadata { get; set; }

    /// <summary>
    /// Gets or sets the better version this job downloads next to the old one, or null for any other
    /// job. Once every file arrived the old version is replaced, or both are kept; when something
    /// failed, the new files are removed and the old version stays as it was.
    /// </summary>
    public VersionUpgrade? VersionUpgrade { get; set; }

    /// <summary>
    /// Gets or sets the video in another language this job's German video takes the place of, or
    /// null. Its audio is built into the new video (or it stays as a version of its own when cut
    /// differently); once the job succeeded the old file and the tracks it no longer needs go.
    /// </summary>
    public string? ReplacesForeignVideo { get; set; }

    /// <summary>
    /// Gets or sets the German video already on disk that takes over the audio of
    /// <see cref="ReplacesForeignVideo"/>, for a job that downloads no video of its own (both versions
    /// were on disk); null when the job's own video download is the target.
    /// </summary>
    public string? ReplacementTarget { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the job adds language versions found by looking up a
    /// video on disk in MediathekViewWeb (counted with the track checks, not as a new download).
    /// </summary>
    public bool IsLanguageVersionLookup { get; set; }
}
