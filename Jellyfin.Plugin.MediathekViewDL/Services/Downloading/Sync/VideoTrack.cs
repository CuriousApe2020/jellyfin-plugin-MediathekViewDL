namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Sync;

/// <summary>
/// A track of a video file.
/// </summary>
/// <param name="Index">The stream index.</param>
/// <param name="Type">"video", "audio", "subtitle", "attachment", ...</param>
/// <param name="Language">The normalized language, or null when untagged.</param>
/// <param name="Source">For an audio track the plugin built in: the URL it came from; else null.</param>
/// <param name="IsAudioDescription">Whether the track is marked as an audio description.</param>
public sealed record VideoTrack(int Index, string Type, string? Language, string? Source, bool IsAudioDescription)
{
    /// <summary>Gets a value indicating whether the plugin built this track in, and can build it again.</summary>
    public bool IsPluginTrack => Source is not null;
}
