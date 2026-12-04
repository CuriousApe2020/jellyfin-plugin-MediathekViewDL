using System.Collections.Generic;
using System.Collections.ObjectModel;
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
    /// Gets or sets the media metadata that should be embedded into the resulting
    /// media files (matroska container via ffmpeg / .strm comment).
    /// </summary>
    public MediaMetadata? MediaMetadata { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the job replaces a whole episode at once - video,
    /// audio tracks and subtitles of a quality upgrade whose length differs from the files on disk.
    /// Every file is written next to its destination first and only swapped in once all of them
    /// arrived and the audio tracks match the new video's length; otherwise nothing is replaced.
    /// </summary>
    public bool ReplaceAsBundle { get; set; }

    /// <summary>
    /// Gets the files a bundle replacement deletes once it is in place: subtitles of the old
    /// version the subscription no longer wants, which would no longer be in sync.
    /// </summary>
    public Collection<string> FilesToRemove { get; } = new();
}
