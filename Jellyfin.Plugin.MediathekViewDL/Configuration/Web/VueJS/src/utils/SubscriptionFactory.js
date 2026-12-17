export const SubscriptionFactory = {
  createDefault: (defaults = {}) => ({
    Name: '',
    IsEnabled: true,
    IsVirtual: false,
    Search: {
      Criteria: [{ Fields: ['Title', 'Topic'], Query: '', IsExclude: false }],
      MinDurationMinutes: defaults.SearchSettings?.MinDurationMinutes || null,
      MaxDurationMinutes: defaults.SearchSettings?.MaxDurationMinutes || null,
      SkipWeekendBroadcasts: defaults.SearchSettings?.SkipWeekendBroadcasts || false,
      MinBroadcastDate: null,
      MaxBroadcastDate: null,
      BroadcastWeekdays: []
    },
    Download: {
      DownloadPath: '',
      UseStreamingUrlFiles: defaults.DownloadSettings?.UseStreamingUrlFiles || false,
      AlwaysCreateSubfolder: defaults.DownloadSettings?.AlwaysCreateSubfolder || false,
      MinHeight: defaults.DownloadSettings?.MinHeight ?? null,
      MaxHeight: defaults.DownloadSettings?.MaxHeight ?? null,
      SelectionOrder: defaults.DownloadSettings?.SelectionOrder || 'HighestToLowest',
      StrictResolution: defaults.DownloadSettings?.StrictResolution || false,
      SkipVideoQualityProbing: defaults.DownloadSettings?.SkipVideoQualityProbing ?? true,
      UpgradeQuality: defaults.DownloadSettings?.UpgradeQuality || false,
      ReplaceDespiteLostSubtitles: defaults.DownloadSettings?.ReplaceDespiteLostSubtitles || false,
      EnhancedDuplicateDetection: defaults.DownloadSettings?.EnhancedDuplicateDetection || false,
      DetectDuplicatesByAirDate: defaults.DownloadSettings?.DetectDuplicatesByAirDate || false,
      DownloadFullVideoForSecondaryAudio: defaults.DownloadSettings?.DownloadFullVideoForSecondaryAudio || false,
      AudioLanguageMode: defaults.DownloadSettings?.AudioLanguageMode ?? 0,
      SelectedAudioLanguages: defaults.DownloadSettings?.SelectedAudioLanguages || '',
      SubtitleLanguageMode: defaults.DownloadSettings?.SubtitleLanguageMode ?? 0,
      AdditionalSubtitleLanguages: defaults.DownloadSettings?.AdditionalSubtitleLanguages || '',
      SkipTtmlSubtitles: defaults.DownloadSettings?.SkipTtmlSubtitles ?? true,
      DetectUndetectedSecondaryAudio: defaults.DownloadSettings?.DetectUndetectedSecondaryAudio || false,
      DetectCrossResultAudioVariants: defaults.DownloadSettings?.DetectCrossResultAudioVariants || false,
      AddAudioToExistingEpisodes: defaults.DownloadSettings?.AddAudioToExistingEpisodes || false,
      SearchLanguageVersions: defaults.DownloadSettings?.SearchLanguageVersions || false,
      CleanAudioTrackLabels: defaults.DownloadSettings?.CleanAudioTrackLabels || false
    },
    Series: {
      EnforceSeriesParsing: defaults.SeriesSettings?.EnforceSeriesParsing || false,
      ExcludeSeries: defaults.SeriesSettings?.ExcludeSeries || false,
      AllowAbsoluteEpisodeNumbering: defaults.SeriesSettings?.AllowAbsoluteEpisodeNumbering || false,
      TreatNonEpisodesAsExtras: defaults.SeriesSettings?.TreatNonEpisodesAsExtras || false,
      SaveTrailers: defaults.SeriesSettings?.SaveTrailers ?? true,
      SaveInterviews: defaults.SeriesSettings?.SaveInterviews ?? true,
      SaveGenericExtras: defaults.SeriesSettings?.SaveGenericExtras ?? true,
      SaveExtrasAsStrm: defaults.SeriesSettings?.SaveExtrasAsStrm || false
    },
    Metadata: {
      OriginalLanguage: defaults.MetadataSettings?.OriginalLanguage || '',
      UndefinedOriginalVersionHandling: defaults.MetadataSettings?.UndefinedOriginalVersionHandling ?? 1,
      BackfillAudioLanguages: defaults.MetadataSettings?.BackfillAudioLanguages ?? true,
      CreateNfo: defaults.MetadataSettings?.CreateNfo || false,
      SaveThumbnail: defaults.MetadataSettings?.SaveThumbnail || false,
      AppendDateToTitle: defaults.MetadataSettings?.AppendDateToTitle || false,
      KeepOriginalTitle: defaults.MetadataSettings?.KeepOriginalTitle || false,
      AppendTimeToTitle: defaults.MetadataSettings?.AppendTimeToTitle || false,
      // Per series, so never taken from the defaults.
      TitleRemovals: '',
      ThreeDigitEpisodeNumbers: false,
      FileNameSuffix: ''
    },
    Accessibility: {
      AllowAudioDescription: defaults.AccessibilitySettings?.AllowAudioDescription || false,
      DownloadClearSpeech: defaults.AccessibilitySettings?.DownloadClearSpeech ?? false,
      DetectUndetectedAudioDescription: defaults.AccessibilitySettings?.DetectUndetectedAudioDescription || false,
      DetectCrossResultAudioDescription: defaults.AccessibilitySettings?.DetectCrossResultAudioDescription || false,
      AddAudioDescriptionToExistingEpisodes: defaults.AccessibilitySettings?.AddAudioDescriptionToExistingEpisodes || false,
      DetectUndetectedClearSpeech: defaults.AccessibilitySettings?.DetectUndetectedClearSpeech || false,
      DetectCrossResultClearSpeech: defaults.AccessibilitySettings?.DetectCrossResultClearSpeech || false,
      AddClearSpeechToExistingEpisodes: defaults.AccessibilitySettings?.AddClearSpeechToExistingEpisodes || false,
      AllowSignLanguage: defaults.AccessibilitySettings?.AllowSignLanguage || false,
      DownloadHearingImpairedSubtitles: defaults.AccessibilitySettings?.DownloadHearingImpairedSubtitles ?? true,
      RequiredAudioLanguage: defaults.AccessibilitySettings?.RequiredAudioLanguage || ''
    }
  })
};
