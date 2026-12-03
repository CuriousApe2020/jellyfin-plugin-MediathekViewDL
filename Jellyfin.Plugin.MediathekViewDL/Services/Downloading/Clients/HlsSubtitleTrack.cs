namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;

/// <summary>
/// A subtitle track listed in an HLS master playlist (<c>#EXT-X-MEDIA:TYPE=SUBTITLES</c>).
/// </summary>
/// <param name="LanguageCode">The track's language as a normalized three-letter code.</param>
/// <param name="Name">The broadcaster's own label, e.g. "Deutsch (Für Gehörlose und Schwerhörige)".</param>
/// <param name="IsForced">Whether the track only covers foreign-language parts (<c>FORCED=YES</c>).</param>
/// <param name="IsHearingImpaired">Whether the track also describes sounds and music (SDH).</param>
/// <param name="PlaylistUrl">The track's own playlist, resolved against the master playlist.</param>
public sealed record HlsSubtitleTrack(
    string LanguageCode,
    string Name,
    bool IsForced,
    bool IsHearingImpaired,
    string PlaylistUrl)
{
    /// <summary>
    /// Gets the file name part that tells Jellyfin the language and kind of the track, e.g.
    /// <c>deu</c>, <c>deu.sdh</c> or <c>eng.forced</c>.
    /// </summary>
    public string FileNameTag => LanguageCode + (IsForced ? ".forced" : IsHearingImpaired ? ".sdh" : string.Empty);
}
