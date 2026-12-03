namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;

/// <summary>
/// Builds the part of a subtitle file name that tells Jellyfin a track's language and kind.
/// </summary>
public static class SubtitleFileNames
{
    /// <summary>
    /// Returns e.g. <c>deu</c>, <c>deu.sdh</c> or <c>eng.forced</c>.
    /// </summary>
    /// <param name="languageCode">The three-letter language code.</param>
    /// <param name="isForced">Whether the track only covers foreign-language parts.</param>
    /// <param name="isHearingImpaired">Whether the track also describes sounds and music.</param>
    /// <returns>The tag to put between the episode name and the extension.</returns>
    public static string Tag(string languageCode, bool isForced, bool isHearingImpaired) =>
        languageCode + (isForced ? ".forced" : isHearingImpaired ? ".sdh" : string.Empty);
}
