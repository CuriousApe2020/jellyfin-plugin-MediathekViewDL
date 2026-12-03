namespace Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration.SubscriptionSettings;

/// <summary>
/// Decides which of the subtitle tracks a broadcaster's stream offers are stored.
/// </summary>
/// <remarks>
/// Applies to the subtitle tracks read from the stream itself (arte offers several per item, e.g.
/// German for the hard of hearing, French, Polish). The single subtitle file MediathekView lists for
/// an item is downloaded as before, regardless of this setting.
/// </remarks>
public enum SubtitleLanguageMode
{
    /// <summary>
    /// Only subtitles in a language of an audio track that is downloaded with the item.
    /// </summary>
    AudioLanguages = 0,

    /// <summary>
    /// Subtitles in a language of a downloaded audio track, plus those listed in
    /// <see cref="BaseDownloadSettings.AdditionalSubtitleLanguages"/>, where available.
    /// </summary>
    AudioAndSelectedLanguages = 1,
}
