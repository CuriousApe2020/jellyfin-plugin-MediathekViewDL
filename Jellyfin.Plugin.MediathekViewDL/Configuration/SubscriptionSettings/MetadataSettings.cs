using System.Xml.Serialization;

namespace Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration.SubscriptionSettings;

/// <summary>
/// Settings for metadata and file naming.
/// </summary>
/// <remarks>
/// <see cref="XmlTypeAttribute"/> is set explicitly to avoid an XmlSerializer type-mapping
/// collision with the upstream plugin's identically-named type when both are loaded side by
/// side - see the remarks on <see cref="PluginConfiguration"/> for the full explanation.
/// </remarks>
[XmlType(TypeName = "MediathekViewDLForkMetadataSettings")]
public record MetadataSettings
{
    /// <summary>
    /// Gets a value indicating whether to create a local .nfo file with metadata (Episode number, description, etc.).
    /// </summary>
    public bool CreateNfo { get; init; } = false;

    /// <summary>
    /// Gets the language to fall back to for an original-version track whose spoken language nothing
    /// names - used when the handling below is set to "use the fallback language". A 3-letter ISO
    /// code such as "eng". Empty means "take the global default for new
    /// subscriptions"; if that is empty too, the track is stored as "und" instead.
    /// </summary>
    /// <remarks>
    /// Shown in the subscription editor under "Sprachfassungen" in the Download tab, next to the
    /// setting it belongs to - it is only stored here because that is where it has always lived, and
    /// moving it would silently drop what users already configured.
    /// </remarks>
    public string? OriginalLanguage { get; init; }

    /// <summary>
    /// Gets what happens to an original-version track whose language nothing names: tag it with
    /// <see cref="OriginalLanguage"/>, store it as "und", or skip it. Defaults to storing it as
    /// "und", which is how the plugin behaved before this setting existed.
    /// </summary>
    public UndefinedOriginalVersionHandling UndefinedOriginalVersionHandling { get; init; }
        = UndefinedOriginalVersionHandling.StoreAsUndetermined;

    /// <summary>
    /// Gets a value indicating whether audio tracks already stored as "und" are renamed and re-tagged
    /// once their real language becomes known - either because a language was configured, or because
    /// the broadcaster named it on a later run (a repeat broadcast that finally carries a proper
    /// code). Defaults to true.
    /// </summary>
    public bool BackfillAudioLanguages { get; init; } = true;

    /// <summary>
    /// Gets a value indicating whether to append the broadcast date to the title.
    /// Useful for shows that don't have unique titles or season/episode numbers.
    /// </summary>
    public bool AppendDateToTitle { get; init; }

    /// <summary>
    /// Gets a value indicating whether to append the broadcast time to the title.
    /// Useful for shows that air multiple times a day (e.g. news).
    /// </summary>
    public bool AppendTimeToTitle { get; init; }

    /// <summary>
    /// Gets a value indicating whether to keep the original title without any automatic cleanup (e.g. removing features, date/time or language info).
    /// </summary>
    public bool KeepOriginalTitle { get; init; }

    /// <summary>
    /// Gets fixed text to remove from every title of this subscription, one entry per line, e.g.
    /// "Die Trödel-Show mit Horst Lichter". Removed case-insensitively together with the separator
    /// joining it to the rest of the title. Ignored when <see cref="KeepOriginalTitle"/> is set.
    /// </summary>
    public string? TitleRemovals { get; init; }

    /// <summary>
    /// Gets a value indicating whether to store the broadcaster's preview image of each item next to
    /// its video as "&lt;video name&gt;-thumb.jpg", which Jellyfin shows as the episode image. Read
    /// from the item's Mediathek page (ZDF, ARD, arte, 3sat, ...).
    /// </summary>
    public bool SaveThumbnail { get; init; }

    /// <summary>
    /// Gets a value indicating whether episode numbers in file names get at least three digits
    /// ("S2026E005" instead of "S2026E05"), for shows with more than 99 episodes per season.
    /// </summary>
    public bool ThreeDigitEpisodeNumbers { get; init; }

    /// <summary>
    /// Gets a value indicating whether file names keep characters such as ? " : * &lt; &gt; |
    /// that Windows forbids. Only characters the server's own file system forbids (on Linux "/"),
    /// plus "\" and control characters, are still replaced. Off by default: such names break on
    /// Windows and on SMB shares opened from Windows.
    /// </summary>
    public bool KeepSpecialCharacters { get; init; }

    /// <summary>
    /// Gets fixed text appended to the title in file names only, never in the NFO title - e.g.
    /// " - Die Trödel-Show mit Horst Lichter" for a library whose file names carry it while the
    /// episode titles do not. Usually paired with <see cref="TitleRemovals"/> removing the same text
    /// from the broadcaster's title, so that every file ends the same way. Empty = nothing appended.
    /// </summary>
    public string? FileNameSuffix { get; init; }
}
