using System.Xml.Serialization;

namespace Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration.SubscriptionSettings;

/// <summary>
/// Base settings for the download process.
/// </summary>
/// <remarks>
/// <see cref="XmlTypeAttribute"/> is set explicitly to avoid an XmlSerializer type-mapping
/// collision with the upstream plugin's identically-named type when both are loaded side by
/// side - see the remarks on <see cref="PluginConfiguration"/> for the full explanation.
/// </remarks>
[XmlType(TypeName = "MediathekViewDLForkBaseDownloadSettings")]
public record BaseDownloadSettings
{
    /// <summary>
    /// Gets a value indicating whether to use streaming URL files (.strm) instead of downloading the actual video files.
    /// </summary>
    public bool UseStreamingUrlFiles { get; init; }

    /// <summary>
    /// Gets which language versions are stored at all - every one that is found, or only the ones
    /// listed in <see cref="SelectedAudioLanguages"/>.
    /// </summary>
    public AudioLanguageMode AudioLanguageMode { get; init; } = AudioLanguageMode.All;

    /// <summary>
    /// Gets the languages to keep when <see cref="AudioLanguageMode"/> is
    /// <see cref="AudioLanguageMode.Selected"/>: ISO 639 codes separated by commas (e.g.
    /// "deu, eng"). Two- and three-letter codes are both accepted and normalized to the
    /// three-letter form; an empty list keeps nothing and is treated as "no filter configured".
    /// </summary>
    public string? SelectedAudioLanguages { get; init; }

    /// <summary>
    /// Gets which of the subtitle tracks offered by the broadcaster's stream are stored: only those
    /// matching a downloaded audio track, or additionally the ones in <see cref="AdditionalSubtitleLanguages"/>.
    /// </summary>
    public SubtitleLanguageMode SubtitleLanguageMode { get; init; } = SubtitleLanguageMode.AudioLanguages;

    /// <summary>
    /// Gets the subtitle languages stored in addition to the audio languages when
    /// <see cref="SubtitleLanguageMode"/> is <see cref="SubtitleLanguageMode.AudioAndSelectedLanguages"/>:
    /// ISO 639 codes separated by commas (e.g. "deu, eng"), two- or three-letter.
    /// </summary>
    public string? AdditionalSubtitleLanguages { get; init; }

    /// <summary>
    /// Gets a value indicating whether a TTML subtitle (".ttml") is left out when the broadcaster offers
    /// the same subtitle as WebVTT. Jellyfin does not read TTML, so the file would only take up space.
    /// </summary>
    public bool SkipTtmlSubtitles { get; init; } = true;

    /// <summary>
    /// Gets a value indicating whether to download the full video for secondary audio languages.
    /// If false, only the audio track will be extracted for secondary languages.
    /// </summary>
    public bool DownloadFullVideoForSecondaryAudio { get; init; }

    /// <summary>
    /// Gets a value indicating whether to detect additional *language* versions that MediathekViewWeb's
    /// search index doesn't surface as a separate result - derived directly from the main video's URL.
    /// Downloaded as separate files next to the main video, the same way a secondary-language item found
    /// via the API is handled. Audio description and "klare Sprache" have their own, separate switch in
    /// <see cref="AccessibilitySettings.DetectUndetectedAudioDescription"/> and
    /// <see cref="AccessibilitySettings.DetectUndetectedClearSpeech"/>.
    /// </summary>
    public bool DetectUndetectedSecondaryAudio { get; init; }

    /// <summary>
    /// Gets a value indicating whether to detect and merge sibling MediathekViewWeb search results that
    /// represent the same episode in a different language into one download job with multiple audio
    /// tracks, instead of downloading them as separate items that collide on the same destination path.
    /// Confirmed
    /// necessary for arte (crawled once per channel variant, e.g. "ARTE.DE"/"ARTE.FR") and for
    /// ZDF/ZDFneo/3sat (crawled once per language, with the language named directly in the title, e.g.
    /// "(Englisch)"). Independent from <see cref="DetectUndetectedSecondaryAudio"/>, which derives
    /// variants from a single URL's own tokens (ARD) rather than from other search results - the two can
    /// be enabled together. Audio description and "klare Sprache" have their own, separate switch in
    /// <see cref="AccessibilitySettings.DetectCrossResultAudioDescription"/> and
    /// <see cref="AccessibilitySettings.DetectCrossResultClearSpeech"/>.
    /// </summary>
    public bool DetectCrossResultAudioVariants { get; init; }

    /// <summary>
    /// Gets a value indicating whether a newly found language version of an episode that already
    /// exists locally is attached to that existing video as an extra audio track, instead of being
    /// downloaded as a second, near-duplicate video file. The existing video file itself is never
    /// touched or rewritten.
    /// </summary>
    /// <remarks>
    /// Requires <see cref="EnhancedDuplicateDetection"/>: that is what reads the library in the first
    /// place, and without it the plugin cannot know an episode is already there. The settings UI
    /// refuses to save the combination "on without duplicate detection" rather than letting it fail
    /// silently at download time.
    /// </remarks>
    public bool AddAudioToExistingEpisodes { get; init; }

    /// <summary>
    /// Gets a value indicating whether MediathekViewWeb is searched for other language versions of the
    /// German videos this subscription downloaded - also when its own search no longer lists them.
    /// The programme is identified by the download history or the metadata embedded in the file; a
    /// version in a language the subscription keeps is built in, synchronised to the picture (or kept
    /// as a version of its own when cut differently). Each video is looked up at most once a week.
    /// </summary>
    public bool SearchLanguageVersions { get; init; }

    /// <summary>
    /// Gets a value indicating whether to build a clean audio track label from language, codec, and
    /// channel info (e.g. "English - AAC - 7.1") and clear the broadcaster's own embedded title/handler
    /// metadata (e.g. "Hessischer Rundfunk mp4toolbox 1.17.1"), instead of leaving that metadata as-is.
    /// Applies to both the main video's audio track and any standalone secondary-audio files.
    /// </summary>
    public bool CleanAudioTrackLabels { get; init; }

    /// <summary>
    /// Gets the minimum desired video height in pixels, or <see langword="null"/> for no limit.
    /// Streams below this height are skipped.
    /// </summary>
    public int? MinHeight { get; init; }

    /// <summary>
    /// Gets the maximum desired video height in pixels, or <see langword="null"/> for no limit.
    /// Streams above this height are skipped.
    /// </summary>
    public int? MaxHeight { get; init; }

    /// <summary>
    /// Gets the order in which available video qualities are preferred.
    /// Defaults to <see cref="QualitySelectionOrder.HighestToLowest"/>.
    /// </summary>
    public QualitySelectionOrder SelectionOrder { get; init; } = QualitySelectionOrder.HighestToLowest;

    /// <summary>
    /// Gets a value indicating whether to exclude streams whose resolution could not be determined
    /// when a height range is configured. If <see langword="false"/>, a fallback estimate based on
    /// the quality index (3→1080p, 2→720p, 1→480p) is used instead.
    /// </summary>
    public bool StrictResolution { get; init; }

    /// <summary>
    /// Gets a value indicating whether the video resolution probing (HTTP availability
    /// check and ffprobe) is skipped during enqueueing and the quality estimated from
    /// the API is used instead. This makes enqueueing significantly faster.
    /// </summary>
    public bool SkipVideoQualityProbing { get; init; } = true;

    /// <summary>
    /// Gets a value indicating whether to always create a subfolder for the subscription (using the subscription name),
    /// even if the content is a movie and the global setting 'UseTopicForMoviePath' is disabled.
    /// </summary>
    public bool AlwaysCreateSubfolder { get; init; }

    /// <summary>
    /// Gets a value indicating whether to enable enhanced duplicate detection.
    /// If enabled, the target directory is scanned for existing files matching the season/episode pattern.
    /// </summary>
    public bool EnhancedDuplicateDetection { get; init; }

    /// <summary>
    /// Gets a value indicating whether duplicates are also recognised by their original broadcast
    /// day, for shows whose reruns come back with new numbers or titles: an item is skipped when an
    /// episode broadcast on the same day is already on disk (its NFO's &lt;aired&gt;, or a date in its
    /// title or file name). And an episode on disk with the same number but a different day no
    /// longer blocks the item. Requires <see cref="EnhancedDuplicateDetection"/>.
    /// </summary>
    public bool DetectDuplicatesByAirDate { get; init; }

    /// <summary>
    /// Gets a value indicating whether an already downloaded video is replaced once the same item
    /// is reachable in a better quality - e.g. when only the low-quality file could be fetched
    /// because the broadcaster's HD file was briefly unreachable. Only happens when the new file
    /// has the same length (within one second) and a higher resolution; subtitles embedded in the
    /// old file are carried over, subtitle and audio files next to it stay as they are.
    /// </summary>
    public bool UpgradeQuality { get; init; }

    /// <summary>
    /// Gets a value indicating whether a better version of another length replaces the old one even
    /// when old subtitles cannot be fetched again (a file the plugin did not download and the new
    /// version brings nothing in its language for, or a subtitle built into the old video). Those
    /// subtitles are lost - they would not fit the new version's timing anyway. Audio tracks are never
    /// given up this way: a language that cannot come along still keeps both versions.
    /// </summary>
    public bool ReplaceDespiteLostSubtitles { get; init; }
}
