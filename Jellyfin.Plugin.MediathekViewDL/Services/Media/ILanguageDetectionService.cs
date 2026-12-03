namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// Interface for the LanguageDetectionService.
/// </summary>
public interface ILanguageDetectionService
{
    /// <summary>
    /// Detects the language from a given title string.
    /// </summary>
    /// <param name="title">The title string to analyze.</param>
    /// <returns>
    /// A <see cref="LanguageDetectionResult"/> saying what the title told us - a named language, an
    /// original-version marker without a language, or nothing at all - together with the cleaned
    /// title. Deciding what to assume in the latter two cases belongs to the caller; see
    /// <see cref="LanguageDetectionResult.Resolve"/>.
    /// </returns>
    LanguageDetectionResult DetectLanguage(string title);
}
