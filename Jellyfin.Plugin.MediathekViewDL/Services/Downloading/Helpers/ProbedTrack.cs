namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Helpers;

/// <summary>
/// A stream of a media file as ffprobe lists it.
/// </summary>
/// <param name="Index">The stream index within the file.</param>
/// <param name="Type">"video", "audio", "subtitle", "attachment", ...</param>
/// <param name="Language">The normalized three-letter language, or null when untagged.</param>
public sealed record ProbedTrack(int Index, string Type, string? Language);
