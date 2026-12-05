namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Sync;

/// <summary>
/// What <see cref="IAudioTrackEmbedder"/> builds in where.
/// </summary>
/// <param name="VideoPath">The video to add the track to.</param>
/// <param name="SourcePath">The downloaded language version whose first audio track is added.</param>
/// <param name="SourceUrl">Where the language version came from, stored on the track.</param>
/// <param name="OutputPath">Where the video with the added track is written.</param>
/// <param name="Offset">The measured offset: a moment at t in the video is at t + offset in the language version.</param>
/// <param name="LanguageCode">The track's language (ISO 639-2).</param>
/// <param name="IsOriginal">Whether to mark the track as the original language.</param>
/// <param name="IsAudioDescription">Whether to mark the track as an audio description.</param>
/// <param name="CleanLabel">Whether to clear the broadcaster's track title.</param>
public sealed record EmbedAudioRequest(
    string VideoPath,
    string SourcePath,
    string SourceUrl,
    string OutputPath,
    double Offset,
    string LanguageCode,
    bool IsOriginal,
    bool IsAudioDescription,
    bool CleanLabel);
