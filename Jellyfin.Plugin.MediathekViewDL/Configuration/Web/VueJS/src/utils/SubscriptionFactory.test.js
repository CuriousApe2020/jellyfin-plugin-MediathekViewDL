import { describe, it, expect } from 'vitest'
import { SubscriptionFactory } from './SubscriptionFactory.js'

describe('SubscriptionFactory', () => {
    describe('createDefault', () => {
        it('ShouldReturnObjectWithEmptyNameAndEnabled_WhenNoDefaultsProvided', () => {
            // Arrange / Act
            const subscription = SubscriptionFactory.createDefault()
            // Assert
            expect(subscription.Name).toBe('')
            expect(subscription.IsEnabled).toBe(true)
        })

        it('ShouldInitializeSearchCriteriaWithTitleAndTopic_WhenNoDefaultsProvided', () => {
            // Arrange / Act
            const subscription = SubscriptionFactory.createDefault()
            // Assert
            expect(subscription.Search.Criteria).toHaveLength(1)
            expect(subscription.Search.Criteria[0].Fields).toEqual(['Title', 'Topic'])
            expect(subscription.Search.Criteria[0].Query).toBe('')
            expect(subscription.Search.Criteria[0].IsExclude).toBe(false)
        })

        it('ShouldUseSearchSettingsDurations_WhenProvided', () => {
            // Arrange
            const defaults = { SearchSettings: { MinDurationMinutes: 5, MaxDurationMinutes: 60 } }
            // Act
            const subscription = SubscriptionFactory.createDefault(defaults)
            // Assert
            expect(subscription.Search.MinDurationMinutes).toBe(5)
            expect(subscription.Search.MaxDurationMinutes).toBe(60)
        })

        it('ShouldTakeSubtitleLanguagesFromDefaults_WhenProvided', () => {
            // Arrange
            const defaults = { DownloadSettings: { SubtitleLanguageMode: 1, AdditionalSubtitleLanguages: 'deu' } }
            // Act
            const subscription = SubscriptionFactory.createDefault(defaults)
            // Assert
            expect(subscription.Download.SubtitleLanguageMode).toBe(1)
            expect(subscription.Download.AdditionalSubtitleLanguages).toBe('deu')
        })

        it('ShouldNotUpgradeQuality_ByDefault', () => {
            // Arrange
            const defaults = {}
            // Act
            const subscription = SubscriptionFactory.createDefault(defaults)
            // Assert
            expect(subscription.Download.UpgradeQuality).toBe(false)
        })

        it('ShouldTakeUpgradeQualityFromDefaults_WhenSwitchedOn', () => {
            // Arrange
            const defaults = { DownloadSettings: { UpgradeQuality: true } }
            // Act
            const subscription = SubscriptionFactory.createDefault(defaults)
            // Assert
            expect(subscription.Download.UpgradeQuality).toBe(true)
        })

        it('ShouldDownloadHearingImpairedSubtitles_ByDefault', () => {
            // Arrange
            const defaults = {}
            // Act
            const subscription = SubscriptionFactory.createDefault(defaults)
            // Assert
            expect(subscription.Accessibility.DownloadHearingImpairedSubtitles).toBe(true)
        })

        it('ShouldTakeHearingImpairedSubtitlesFromDefaults_WhenSwitchedOff', () => {
            // Arrange
            const defaults = { AccessibilitySettings: { DownloadHearingImpairedSubtitles: false } }
            // Act
            const subscription = SubscriptionFactory.createDefault(defaults)
            // Assert
            expect(subscription.Accessibility.DownloadHearingImpairedSubtitles).toBe(false)
        })

        it('ShouldOnlyTakeSubtitlesForTheAudio_ByDefault', () => {
            // Arrange
            const defaults = {}
            // Act
            const subscription = SubscriptionFactory.createDefault(defaults)
            // Assert
            expect(subscription.Download.SubtitleLanguageMode).toBe(0)
            expect(subscription.Download.AdditionalSubtitleLanguages).toBe('')
        })

        it('ShouldUseDownloadSettingsFlags_WhenProvided', () => {
            // Arrange
            const defaults = {
                DownloadSettings: {
                    UseStreamingUrlFiles: true,
                    AlwaysCreateSubfolder: true,
                    MinHeight: 720,
                    MaxHeight: 2160,
                    SelectionOrder: 'LowestToHighest',
                    StrictResolution: true,
                    SkipVideoQualityProbing: false,
                    EnhancedDuplicateDetection: true,
                    DownloadFullVideoForSecondaryAudio: true
                }
            }
            // Act
            const subscription = SubscriptionFactory.createDefault(defaults)
            // Assert
            expect(subscription.Download.UseStreamingUrlFiles).toBe(true)
            expect(subscription.Download.AlwaysCreateSubfolder).toBe(true)
            expect(subscription.Download.MinHeight).toBe(720)
            expect(subscription.Download.MaxHeight).toBe(2160)
            expect(subscription.Download.SelectionOrder).toBe('LowestToHighest')
            expect(subscription.Download.StrictResolution).toBe(true)
            expect(subscription.Download.SkipVideoQualityProbing).toBe(false)
            expect(subscription.Download.EnhancedDuplicateDetection).toBe(true)
            expect(subscription.Download.DownloadFullVideoForSecondaryAudio).toBe(true)
        })

        it('ShouldDefaultHeightRangeToNullAndOrderToHighestToLowest_WhenNotProvided', () => {
            // Arrange / Act
            const subscription = SubscriptionFactory.createDefault({})
            // Assert
            expect(subscription.Download.MinHeight).toBeNull()
            expect(subscription.Download.MaxHeight).toBeNull()
            expect(subscription.Download.SelectionOrder).toBe('HighestToLowest')
            expect(subscription.Download.StrictResolution).toBe(false)
            expect(subscription.Download.SkipVideoQualityProbing).toBe(true)
        })

        it('ShouldUseSeriesSettingsFlags_WhenProvided', () => {
            // Arrange
            const defaults = {
                SeriesSettings: {
                    EnforceSeriesParsing: true,
                    ExcludeSeries: true,
                    AllowAbsoluteEpisodeNumbering: true,
                    TreatNonEpisodesAsExtras: true,
                    SaveTrailers: false,
                    SaveInterviews: false,
                    SaveGenericExtras: false,
                    SaveExtrasAsStrm: true
                }
            }
            // Act
            const subscription = SubscriptionFactory.createDefault(defaults)
            // Assert
            expect(subscription.Series.EnforceSeriesParsing).toBe(true)
            expect(subscription.Series.ExcludeSeries).toBe(true)
            expect(subscription.Series.AllowAbsoluteEpisodeNumbering).toBe(true)
            expect(subscription.Series.TreatNonEpisodesAsExtras).toBe(true)
            expect(subscription.Series.SaveTrailers).toBe(false)
            expect(subscription.Series.SaveInterviews).toBe(false)
            expect(subscription.Series.SaveGenericExtras).toBe(false)
            expect(subscription.Series.SaveExtrasAsStrm).toBe(true)
        })

        it('ShouldDefaultSaveTrailersAndInterviewsToTrue_WhenNotProvided', () => {
            // Arrange / Act
            const subscription = SubscriptionFactory.createDefault({})
            // Assert
            expect(subscription.Series.SaveTrailers).toBe(true)
            expect(subscription.Series.SaveInterviews).toBe(true)
            expect(subscription.Series.SaveGenericExtras).toBe(true)
        })

        it('ShouldDefaultExcludeSeriesToFalse_WhenNotProvided', () => {
            // Arrange / Act
            const subscription = SubscriptionFactory.createDefault({})
            // Assert
            expect(subscription.Series.ExcludeSeries).toBe(false)
        })

        it('ShouldUseMetadataSettingsFlags_WhenProvided', () => {
            // Arrange
            const defaults = {
                MetadataSettings: {
                    OriginalLanguage: 'deu',
                    CreateNfo: true,
                    SaveThumbnail: true,
                    AppendDateToTitle: true,
                    KeepOriginalTitle: true,
                    AppendTimeToTitle: true
                }
            }
            // Act
            const subscription = SubscriptionFactory.createDefault(defaults)
            // Assert
            expect(subscription.Metadata.OriginalLanguage).toBe('deu')
            expect(subscription.Metadata.CreateNfo).toBe(true)
            expect(subscription.Metadata.SaveThumbnail).toBe(true)
            expect(subscription.Metadata.AppendDateToTitle).toBe(true)
            expect(subscription.Metadata.KeepOriginalTitle).toBe(true)
            expect(subscription.Metadata.AppendTimeToTitle).toBe(true)
        })

        it('ShouldNotTakeTitleRemovalsFromDefaults', () => {
            // Arrange
            const defaults = { MetadataSettings: { TitleRemovals: 'Die Trödel-Show mit Horst Lichter' } }

            // Act
            const subscription = SubscriptionFactory.createDefault(defaults)

            // Assert
            expect(subscription.Metadata.TitleRemovals).toBe('')
        })

        it('ShouldUseAccessibilitySettingsFlags_WhenProvided', () => {
            // Arrange
            const defaults = {
                AccessibilitySettings: {
                    AllowAudioDescription: true,
                    AllowSignLanguage: true,
                    RequiredAudioLanguage: 'eng'
                }
            }
            // Act
            const subscription = SubscriptionFactory.createDefault(defaults)
            // Assert
            expect(subscription.Accessibility.AllowAudioDescription).toBe(true)
            expect(subscription.Accessibility.AllowSignLanguage).toBe(true)
            expect(subscription.Accessibility.RequiredAudioLanguage).toBe('eng')
        })

        it('ShouldKeepTheTwoAccessibilityKindsApart_WhenOnlyOneIsConfigured', () => {
            // Arrange: audio description looks for its own tracks, "klare Sprache" does not.
            const defaults = {
                AccessibilitySettings: {
                    AllowAudioDescription: true,
                    DetectUndetectedAudioDescription: true,
                    DetectCrossResultAudioDescription: true,
                    AddAudioDescriptionToExistingEpisodes: true
                }
            }
            // Act
            const subscription = SubscriptionFactory.createDefault(defaults)
            // Assert
            expect(subscription.Accessibility.DetectUndetectedAudioDescription).toBe(true)
            expect(subscription.Accessibility.DetectCrossResultAudioDescription).toBe(true)
            expect(subscription.Accessibility.AddAudioDescriptionToExistingEpisodes).toBe(true)
            expect(subscription.Accessibility.DetectUndetectedClearSpeech).toBe(false)
            expect(subscription.Accessibility.DetectCrossResultClearSpeech).toBe(false)
            expect(subscription.Accessibility.AddClearSpeechToExistingEpisodes).toBe(false)
        })

        it('ShouldDefaultClearSpeechToOff_WhenNotProvided', () => {
            // Act
            const subscription = SubscriptionFactory.createDefault()
            // Assert
            expect(subscription.Accessibility.DownloadClearSpeech).toBe(false)
        })

        it('ShouldDefaultRequiredAudioLanguageToEmptyString_WhenNotProvided', () => {
            // Act
            const subscription = SubscriptionFactory.createDefault()
            // Assert: empty string, not undefined - so it binds cleanly to a text input
            expect(subscription.Accessibility.RequiredAudioLanguage).toBe('')
        })

        it('ShouldReturnIndependentObjects_WhenCalledMultipleTimes', () => {
            // Arrange / Act
            const a = SubscriptionFactory.createDefault()
            const b = SubscriptionFactory.createDefault()
            a.Name = 'changed'
            // Assert
            expect(b.Name).toBe('')
            expect(a.Search).not.toBe(b.Search)
        })

        it('ShouldSetDownloadPathToEmptyString_WhenCalled', () => {
            // Arrange / Act
            const subscription = SubscriptionFactory.createDefault()
            // Assert
            expect(subscription.Download.DownloadPath).toBe('')
        })
    })
})
