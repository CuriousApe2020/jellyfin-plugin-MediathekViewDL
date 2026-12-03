namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// What a broadcaster lookup for an original-version language established.
/// </summary>
public enum OriginalVersionLanguageOutcome
{
    /// <summary>
    /// The broadcaster could not be asked: a network error, a timeout, or a server error.
    /// Worth asking again on the next run.
    /// </summary>
    Unavailable = 0,

    /// <summary>
    /// The broadcaster named the language.
    /// </summary>
    Found = 1,

    /// <summary>
    /// The broadcaster answered, but its answer names no language for this item.
    /// </summary>
    NotNamed = 2,

    /// <summary>
    /// The broadcaster no longer knows the item (HTTP 404) - typically an entry it has taken down.
    /// </summary>
    Gone = 3,
}
