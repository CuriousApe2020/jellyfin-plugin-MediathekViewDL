namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// What the title actually told us about an item's language.
/// </summary>
/// <remarks>
/// This exists because the three cases below used to be squeezed into a single language-code
/// string, which lost the one thing callers most needed to know: <em>why</em> detection answered
/// the way it did. A title that said nothing was answered with a guessed default, and a title that
/// explicitly announced an original version was answered with "und" - so downstream code could not
/// tell "the broadcaster named German", "we assumed German because the channel is German" and
/// "the broadcaster said original version but never said which language" apart. Every broadcaster
/// whose quirks needed handling therefore grew its own component to reconstruct that lost
/// distinction. Reporting the finding instead means callers apply their own policy to a fact
/// rather than reverse-engineering a guess.
/// </remarks>
public enum LanguageFinding
{
    /// <summary>
    /// The title carried no language information at all. The caller decides what to assume - see
    /// <see cref="ChannelDefaultLanguage"/>, which knows that an ARTE.FR item with no marker is
    /// French rather than German.
    /// </summary>
    NotFound = 0,

    /// <summary>
    /// The title named a language, and it is in
    /// <see cref="LanguageDetectionResult.LanguageCode"/>.
    /// </summary>
    Named = 1,

    /// <summary>
    /// The title announced an original version ("OV", "OmU", "Originalversion", ...) without
    /// naming the language. This is a fact about the item, not a missing value: the caller may be
    /// able to look the language up at the broadcaster, fall back to a configured one, store the
    /// track as undetermined, or skip it - see <see cref="OriginalVersionLanguagePolicy"/>.
    /// </summary>
    OriginalVersionUnnamed = 2,
}
