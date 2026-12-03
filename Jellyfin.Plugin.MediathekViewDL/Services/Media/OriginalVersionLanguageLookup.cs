namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// The answer one broadcaster lookup gave for an item's original-version language.
/// </summary>
/// <remarks>
/// A bare language code could not tell "the broadcaster has no language for this item" apart from
/// "the broadcaster could not be asked right now". Both came back as null, so every subscription
/// run asked again for every item - about 2,300 requests a day for 635 items in practice, most of
/// them with the same empty answer. Keeping the outcome lets
/// <see cref="OriginalVersionLanguageResolver"/> remember the answers that will not change soon and
/// retry only the ones that failed.
/// </remarks>
/// <param name="Outcome">What the lookup established.</param>
/// <param name="Language">The ISO 639-2 language code when <paramref name="Outcome"/> is
/// <see cref="OriginalVersionLanguageOutcome.Found"/>; otherwise null.</param>
public sealed record OriginalVersionLanguageLookup(OriginalVersionLanguageOutcome Outcome, string? Language)
{
    /// <summary>
    /// Gets a lookup that found no answer because the broadcaster could not be asked right now.
    /// </summary>
    public static OriginalVersionLanguageLookup Unavailable { get; } = new(OriginalVersionLanguageOutcome.Unavailable, null);

    /// <summary>
    /// Gets a lookup where the broadcaster answered but did not name a language.
    /// </summary>
    public static OriginalVersionLanguageLookup NotNamed { get; } = new(OriginalVersionLanguageOutcome.NotNamed, null);

    /// <summary>
    /// Gets a lookup where the broadcaster no longer knows the item at all.
    /// </summary>
    public static OriginalVersionLanguageLookup Gone { get; } = new(OriginalVersionLanguageOutcome.Gone, null);

    /// <summary>
    /// Creates a lookup that found a language, or a <see cref="NotNamed"/> one when
    /// <paramref name="language"/> is empty.
    /// </summary>
    /// <param name="language">The language code the broadcaster named, if any.</param>
    /// <returns>The lookup result.</returns>
    public static OriginalVersionLanguageLookup FromLanguage(string? language) =>
        string.IsNullOrWhiteSpace(language) ? NotNamed : new(OriginalVersionLanguageOutcome.Found, language);
}
