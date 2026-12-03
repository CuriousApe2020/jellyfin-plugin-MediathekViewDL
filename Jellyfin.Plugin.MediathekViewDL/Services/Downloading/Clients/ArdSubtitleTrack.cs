namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;

/// <summary>
/// A subtitle track ARD's page-gateway lists for an item.
/// </summary>
/// <param name="LanguageCode">The track's language as a normalized three-letter code.</param>
/// <param name="IsForced">Whether ARD marks the track "forced" (only foreign-language parts).</param>
/// <param name="IsHearingImpaired">Whether ARD marks the track "closed-captions" (with sounds and music).</param>
/// <param name="Url">The subtitle file, WebVTT where ARD offers it.</param>
public sealed record ArdSubtitleTrack(string LanguageCode, bool IsForced, bool IsHearingImpaired, string Url)
{
    /// <summary>
    /// Gets the file extension matching the format of <see cref="Url"/>.
    /// </summary>
    public string Extension => ArdSubtitleTrackReader.IsWebVtt(Url) ? ".vtt" : ".ttml";

    /// <summary>
    /// Gets the file name part that tells Jellyfin the language and kind of the track.
    /// </summary>
    public string FileNameTag => SubtitleFileNames.Tag(LanguageCode, IsForced, IsHearingImpaired);
}
