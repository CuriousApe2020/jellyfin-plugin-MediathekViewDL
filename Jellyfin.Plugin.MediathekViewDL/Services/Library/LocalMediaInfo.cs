using System;
using System.Diagnostics.CodeAnalysis;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Library;

/// <summary>
/// Contains information about a local media file.
/// </summary>
public record LocalMediaInfo
{
    /// <summary>
    /// Gets the path to the file on disk.
    /// </summary>
    public required string FilePath { get; init; }

    /// <summary>
    /// Gets the width of the video in pixels.
    /// </summary>
    public int? Width { get; init; }

    /// <summary>
    /// Gets the height of the video in pixels.
    /// </summary>
    public int? Height { get; init; }

    /// <summary>
    /// Gets the duration of the media.
    /// </summary>
    public TimeSpan? Duration { get; init; }

    /// <summary>
    /// Gets the size of the file in bytes.
    /// </summary>
    public long? FileSize { get; init; }

    /// <summary>
    /// Gets the frame rate of the video stream in frames per second, if there is one.
    /// </summary>
    public double? FrameRate { get; init; }

    /// <summary>
    /// Gets the bit rate of the first audio stream in bits per second, if known.
    /// </summary>
    public long? AudioBitRate { get; init; }

    /// <summary>
    /// Gets where the file's timeline begins, in seconds (ffmpeg's start_time of the container).
    /// </summary>
    public double? StartTime { get; init; }

    /// <summary>
    /// Checks if the media info is valid (all properties have values).
    /// </summary>
    /// <returns>Returns true if all properties have values.</returns>
    [MemberNotNullWhen(true, nameof(FileSize), nameof(Duration), nameof(Width), nameof(Height))]
    public bool IsValid() =>
        this is { FileSize: not null, Duration: not null, Width: not null, Height: not null };
}
