namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// The result of a language detection operation: what the title said, and the title with the
/// language marker taken out.
/// </summary>
public class LanguageDetectionResult
{
    /// <summary>
    /// Gets or sets what the title told us. Callers should branch on this rather than inspecting
    /// <see cref="LanguageCode"/>, which is only filled in for <see cref="LanguageFinding.Named"/>.
    /// </summary>
    public required LanguageFinding Finding { get; set; }

    /// <summary>
    /// Gets or sets the detected language as a three-letter ISO 639-2/T code ("deu", "eng"), or
    /// null for every finding other than <see cref="LanguageFinding.Named"/>. Always normalized
    /// through <see cref="LanguageCodes"/>, so a title marked "en" reports "eng" like everything
    /// else in the plugin.
    /// </summary>
    public string? LanguageCode { get; set; }

    /// <summary>
    /// Gets or sets the specific identifier string that was matched in the title (e.g., "German", "OV", "nld").
    /// </summary>
    public string? MatchedIdentifier { get; set; }

    /// <summary>
    /// Gets or sets the title after removing the matched language identifier and cleaning up surrounding delimiters.
    /// </summary>
    public required string CleanedTitle { get; set; }

    /// <summary>
    /// Resolves the finding to the language code to actually tag the item with: the named language
    /// when there is one, the caller's default when the title said nothing, and "und" when the
    /// title announced an original version whose language it never named.
    /// </summary>
    /// <param name="defaultLanguage">
    /// The language to assume when the title carried no language information - usually
    /// <see cref="ChannelDefaultLanguage.GetDefault"/> for the item's channel.
    /// </param>
    /// <returns>The three-letter language code.</returns>
    /// <remarks>
    /// The original-version case deliberately does not fall back to <paramref name="defaultLanguage"/>:
    /// an item announced as the original version is precisely the one that is <em>not</em> in the
    /// channel's default language, so guessing the default there would be worse than admitting the
    /// language is unknown. Callers that can do better - a broadcaster lookup, a configured
    /// fallback - should check for <see cref="LanguageFinding.OriginalVersionUnnamed"/> and act on
    /// it before calling this.
    /// </remarks>
    public string Resolve(string defaultLanguage)
    {
        return Finding switch
        {
            LanguageFinding.Named => LanguageCode ?? LanguageCodes.Undetermined,
            LanguageFinding.OriginalVersionUnnamed => LanguageCodes.Undetermined,
            _ => LanguageCodes.Normalize(defaultLanguage) ?? LanguageCodes.Undetermined,
        };
    }
}
