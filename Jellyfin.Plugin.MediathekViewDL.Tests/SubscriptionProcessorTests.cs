using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration.Groups;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Queue;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using MediathekView.Api;
using MediathekView.Api.Converters;
using MediathekView.Api.Exceptions;
using MediathekView.Api.External;
using MediathekView.Api.External.Models;
using MediathekView.Api.Models;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests
{
    public class SubscriptionProcessorTests
    {
        private readonly Mock<ILogger<SubscriptionProcessor>> _loggerMock;
        private readonly Mock<IMediathekViewApiClient> _apiClientMock;
        private readonly Mock<IVideoParser> _videoParserMock;
        private readonly Mock<ILocalMediaScanner> _localMediaScannerMock;
        private readonly Mock<IFileNameBuilderService> _fileNameBuilderServiceMock;
        private readonly Mock<IFFmpegService> _ffmpegServiceMock;
        private readonly Mock<IDownloadHistoryRepository> _downloadHistoryRepositoryMock;
        private readonly Mock<IConfigurationProvider> _configurationProviderMock;
        private readonly Mock<IHlsSubtitleTrackReader> _subtitleTrackReaderMock = new();
        private readonly Mock<IArdSubtitleTrackReader> _ardSubtitleTrackReaderMock = new();
        private readonly Mock<IUrlValidationService> _subtitleUrlValidationMock = CreateSubtitleUrlValidation();
        private readonly Mock<IQualityUpgradeService> _qualityUpgradeServiceMock = new();
        private readonly Mock<IDownloadQueueManager> _downloadQueueManagerMock;
        private readonly Mock<IOriginalVersionLanguageResolver> _originalVersionLanguageResolverMock;
        private readonly Mock<IUndefinedAudioLanguageBackfill> _undefinedAudioLanguageBackfillMock;
        private readonly IVideoQualitySelector _qualitySelector;
        private readonly SubscriptionProcessor _processor;

        public SubscriptionProcessorTests()
        {
            _loggerMock = new Mock<ILogger<SubscriptionProcessor>>();
            _apiClientMock = new Mock<IMediathekViewApiClient>();
            _videoParserMock = new Mock<IVideoParser>();
            _localMediaScannerMock = new Mock<ILocalMediaScanner>();
            _fileNameBuilderServiceMock = new Mock<IFileNameBuilderService>();
            _ffmpegServiceMock = new Mock<IFFmpegService>();
            _downloadHistoryRepositoryMock = new Mock<IDownloadHistoryRepository>();
            _configurationProviderMock = new Mock<IConfigurationProvider>();
            _downloadQueueManagerMock = new Mock<IDownloadQueueManager>();
            _originalVersionLanguageResolverMock = new Mock<IOriginalVersionLanguageResolver>();
            _undefinedAudioLanguageBackfillMock = new Mock<IUndefinedAudioLanguageBackfill>();

            // Default setup: Probing returns null (resolution unknown, fallback estimate used)
            _configurationProviderMock
                .Setup(x => x.Configuration)
                .Returns(new PluginConfiguration());

            // Default setup: no original-version language could be resolved.
            _originalVersionLanguageResolverMock
                .Setup(x => x.TryGetOriginalVersionLanguageAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string?)null);

            // Default setup: the stream lists no subtitle tracks of its own.
            _subtitleTrackReaderMock
                .Setup(x => x.GetSubtitleTracksAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(Array.Empty<HlsSubtitleTrack>());
            _ardSubtitleTrackReaderMock
                .Setup(x => x.GetSubtitleTracksAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(Array.Empty<ArdSubtitleTrack>());

            _qualitySelector = CreateQualitySelector(_ffmpegServiceMock);

            _processor = new SubscriptionProcessor(
                _loggerMock.Object,
                _apiClientMock.Object,
                _videoParserMock.Object,
                _localMediaScannerMock.Object,
                _fileNameBuilderServiceMock.Object,
                _ffmpegServiceMock.Object,
                _downloadHistoryRepositoryMock.Object,
                _configurationProviderMock.Object,
                _downloadQueueManagerMock.Object,
                _originalVersionLanguageResolverMock.Object,
                _undefinedAudioLanguageBackfillMock.Object,
                _qualitySelector,
                new SubtitleJobBuilder(_subtitleTrackReaderMock.Object, _ardSubtitleTrackReaderMock.Object, _subtitleUrlValidationMock.Object, Mock.Of<ILogger<SubtitleJobBuilder>>()),
                _qualityUpgradeServiceMock.Object
            );
        }

        private static VideoQualitySelector CreateQualitySelector(Mock<IFFmpegService> ffmpegServiceMock)
        {
            return new VideoQualitySelector(
                new Mock<ILogger<VideoQualitySelector>>().Object,
                ffmpegServiceMock.Object);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldReturnJob_WhenNewItemFound()
        {
            // Arrange
            var subscription = new Subscription { Name = "TestSub" };
            var item = new ResultItem
            {
                Id = "123",
                Title = "TestTitle",
                UrlVideo = "http://test.com/video.mp4"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock
                .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            var videoInfo = new VideoInfo { Title = "TestTitle", Language = "deu" };
            _videoParserMock
                .Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mp4" });

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Single(jobs);
            var job = jobs[0];
            Assert.Equal("123", job.ItemId);
            Assert.Equal("TestTitle", job.Title);
            Assert.Single(job.DownloadItems);
            Assert.Equal("http://test.com/video.mp4", job.DownloadItems.First().SourceUrl);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldRemoveTitlePartsFromNfoTitleOnly()
        {
            // Arrange
            var subscription = new Subscription
            {
                Name = "Bares für Rares - die tägliche Show",
                Metadata = new MetadataSettings { CreateNfo = true, TitleRemovals = "Die Trödel-Show mit Horst Lichter" }
            };
            var item = new ResultItem
            {
                Id = "123",
                Title = "Wer setzt sich ins Eis? - Die Trödel-Show mit Horst Lichter",
                UrlVideo = "http://test.com/video.mp4"
            };
            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };
            _apiClientMock
                .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));
            _videoParserMock
                .Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(new VideoInfo { Title = item.Title, Language = "deu", SeasonNumber = 2026, EpisodeNumber = 223, IsShow = true });
            VideoInfo? fileNameInfo = null;
            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Callback((VideoInfo v, Subscription _, DownloadContext _, FileType? _) => fileNameInfo ??= v)
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mkv", NfoFilePath = "/tmp/video.nfo" });

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert: the NFO title loses the part, the file name keeps the broadcaster's title.
            var job = Assert.Single(jobs);
            Assert.Equal("Wer setzt sich ins Eis?", job.NfoMetadata?.Title);
            Assert.Equal("Wer setzt sich ins Eis? - Die Trödel-Show mit Horst Lichter", fileNameInfo?.Title);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldNotDetectSecondaryAudio_WhenDisabled()
        {
            // Arrange
            var subscription = new Subscription { Name = "TestSub" };
            var item = new ResultItem
            {
                Id = "123",
                Title = "TestTitle",
                UrlVideoHd = "http://test.com/video_sendeton_1080p.mp4"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock
                .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            var videoInfo = new VideoInfo { Title = "TestTitle", Language = "deu" };
            _videoParserMock
                .Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mkv" });

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Single(jobs);
            Assert.Single(jobs[0].DownloadItems);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldQueueDetectedSecondaryAudio_WhenEnabled()
        {
            // Arrange
            var subscription = new Subscription
            {
                Name = "TestSub",
                Download = new DownloadSettings
                {
                    DetectUndetectedSecondaryAudio = true,
                    CleanAudioTrackLabels = true,
                },
                Accessibility = new AccessibilitySettings
                {
                    AllowAudioDescription = true,
                    DownloadClearSpeech = false,
                    DetectUndetectedAudioDescription = true,
                }
            };
            var item = new ResultItem
            {
                Id = "123",
                Title = "TestTitle",
                UrlVideoHd = "http://test.com/video_sendeton_1080p.mp4",
                UrlWebsite = "https://www.ardmediathek.de/video/Y3JpZDovL2Rhc2Vyc3RlLmRlL2FiYzEyMw"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock
                .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            var videoInfo = new VideoInfo { Title = "TestTitle", Language = "deu" };
            _videoParserMock
                .Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mkv" });

            _originalVersionLanguageResolverMock
                .Setup(x => x.TryGetOriginalVersionLanguageAsync(item.UrlWebsite, It.IsAny<CancellationToken>()))
                .ReturnsAsync("eng");

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Single(jobs);
            var items = jobs[0].DownloadItems.ToList();

            // Main video + original-version + audio-description (clear-speech disabled) = 3 items.
            Assert.Equal(3, items.Count);

            // The original-version language resolver looked up the real language via the item's
            // website URL, instead of falling back to the URL-derived "und" placeholder.
            var originalVersion = items.Single(i => i.SourceUrl.Contains("_originalversion_", StringComparison.Ordinal));
            Assert.Equal("eng", originalVersion.Language);
            Assert.False(originalVersion.IsAudioDescription);
            Assert.Equal(DownloadType.AudioExtraction, originalVersion.JobType);

            var audioDescription = items.Single(i => i.SourceUrl.Contains("_audiodeskription_", StringComparison.Ordinal));
            Assert.Equal("deu", audioDescription.Language);
            Assert.True(audioDescription.IsAudioDescription);

            Assert.DoesNotContain(items, i => i.SourceUrl.Contains("_klaresprache_", StringComparison.Ordinal));

            // CleanAudioTrackLabels is enabled on the subscription, so every queued item - main video
            // and both detected secondary tracks - should carry it through.
            Assert.All(items, i => Assert.True(i.CleanAudioTrackLabel));
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldUseConfiguredOriginalLanguage_WhenResolverFindsNothing()
        {
            // Arrange
            var subscription = new Subscription
            {
                Name = "TestSub",
                Download = new DownloadSettings
                {
                    DetectUndetectedSecondaryAudio = true,
                },
                Metadata = new MetadataSettings { UndefinedOriginalVersionHandling = UndefinedOriginalVersionHandling.UseFallbackLanguage, OriginalLanguage = "eng" }
            };
            var item = new ResultItem
            {
                Id = "123",
                Title = "TestTitle",
                UrlVideoHd = "http://test.com/video_sendeton_1080p.mp4",
                UrlWebsite = "https://www.ardmediathek.de/video/Y3JpZDovL2Rhc2Vyc3RlLmRlL2FiYzEyMw"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock
                .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            var videoInfo = new VideoInfo { Title = "TestTitle", Language = "deu" };
            _videoParserMock
                .Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mkv" });

            // The broadcaster has nothing to say about this item's original version.
            _originalVersionLanguageResolverMock
                .Setup(x => x.TryGetOriginalVersionLanguageAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string?)null);

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert - the subscription's own setting takes over from the "und" placeholder.
            var originalVersion = jobs[0].DownloadItems.Single(i => i.SourceUrl.Contains("_originalversion_", StringComparison.Ordinal));
            Assert.Equal("eng", originalVersion.Language);
            Assert.EndsWith(".eng.mka", originalVersion.DestinationPath, StringComparison.Ordinal);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldDownloadTheOriginalVersionAsTheVideo_WhenTheMainLanguageIsNotSelected()
        {
            // Arrange: only English is wanted, the item's own audio is German. The English version
            // has to become the video itself - there would otherwise be nothing to attach it to.
            var subscription = new Subscription
            {
                Name = "TestSub",
                Download = new DownloadSettings
                {
                    AudioLanguageMode = AudioLanguageMode.Selected,
                    SelectedAudioLanguages = "eng",
                }
            };
            var item = new ResultItem
            {
                Id = "123",
                Title = "TestTitle",
                UrlVideoHd = "http://test.com/video_sendeton_1080p.mp4",
                UrlWebsite = "https://www.ardmediathek.de/video/Y3JpZDovL2Rhc2Vyc3RlLmRlL2FiYzEyMw"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock
                .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            _videoParserMock
                .Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(new VideoInfo { Title = "TestTitle", Language = "deu" });

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mkv" });

            _originalVersionLanguageResolverMock
                .Setup(x => x.TryGetOriginalVersionLanguageAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync("eng");

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert: one video, and it is the original-version URL - no German track anywhere.
            Assert.Single(jobs);
            var mainVideo = Assert.Single(jobs[0].DownloadItems, i => i.JobType == DownloadType.FFmpegDownload);
            Assert.Contains("_originalversion_", mainVideo.SourceUrl, StringComparison.Ordinal);
            Assert.DoesNotContain(jobs[0].DownloadItems, i => i.Language == "deu");
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldSkipTheItem_WhenNoVersionIsInASelectedLanguage()
        {
            // Arrange: only French is wanted; the item is German and its original version English.
            var subscription = new Subscription
            {
                Name = "TestSub",
                Download = new DownloadSettings
                {
                    AudioLanguageMode = AudioLanguageMode.Selected,
                    SelectedAudioLanguages = "fra",
                }
            };
            var item = new ResultItem
            {
                Id = "123",
                Title = "TestTitle",
                UrlVideoHd = "http://test.com/video_sendeton_1080p.mp4",
                UrlWebsite = "https://www.ardmediathek.de/video/Y3JpZDovL2Rhc2Vyc3RlLmRlL2FiYzEyMw"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock
                .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            _videoParserMock
                .Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(new VideoInfo { Title = "TestTitle", Language = "deu" });

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mkv" });

            _originalVersionLanguageResolverMock
                .Setup(x => x.TryGetOriginalVersionLanguageAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync("eng");

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Empty(jobs);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldSkipClearSpeechVersions_WhenTheyAreSwitchedOff()
        {
            var subscription = new Subscription
            {
                Name = "TestSub",
                Accessibility = new AccessibilitySettings { DownloadClearSpeech = false }
            };
            var item = new ResultItem
            {
                Id = "123",
                Title = "TestTitle (Klare Sprache)",
                UrlVideo = "http://test.com/video.mp4"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock
                .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            _videoParserMock
                .Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(new VideoInfo { Title = "TestTitle", Language = "deu", HasClearLanguage = true });

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mkv" });

            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            Assert.Empty(jobs);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldLeaveOutTheOriginalVersion_WhenNothingNamesItsLanguageAndSkippingWasAskedFor()
        {
            // Arrange: the ARD/ONE case - the broadcaster only says "original version", the user set
            // no original language, and undetermined tracks are switched off.
            var subscription = new Subscription
            {
                Name = "TestSub",
                Download = new DownloadSettings
                {
                    DetectUndetectedSecondaryAudio = true,
                },
                Metadata = new MetadataSettings { UndefinedOriginalVersionHandling = UndefinedOriginalVersionHandling.SkipTrack }
            };
            var item = new ResultItem
            {
                Id = "123",
                Title = "TestTitle",
                UrlVideoHd = "http://test.com/video_sendeton_1080p.mp4",
                UrlWebsite = "https://www.ardmediathek.de/video/Y3JpZDovL2Rhc2Vyc3RlLmRlL2FiYzEyMw"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock
                .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            var videoInfo = new VideoInfo { Title = "TestTitle", Language = "deu" };
            _videoParserMock
                .Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mkv" });

            _originalVersionLanguageResolverMock
                .Setup(x => x.TryGetOriginalVersionLanguageAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string?)null);

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert: the track is left out entirely, and the main video is downloaded as usual.
            Assert.DoesNotContain(jobs[0].DownloadItems, i => i.SourceUrl.Contains("_originalversion_", StringComparison.Ordinal));
            Assert.Single(jobs[0].DownloadItems, i => i.JobType == DownloadType.FFmpegDownload);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldTagTheOriginalVersion_WhenAFallbackLanguageIsConfigured()
        {
            var subscription = new Subscription
            {
                Name = "TestSub",
                Download = new DownloadSettings
                {
                    DetectUndetectedSecondaryAudio = true,
                },
                Metadata = new MetadataSettings { UndefinedOriginalVersionHandling = UndefinedOriginalVersionHandling.UseFallbackLanguage, OriginalLanguage = "eng" }
            };
            var item = new ResultItem
            {
                Id = "123",
                Title = "TestTitle",
                UrlVideoHd = "http://test.com/video_sendeton_1080p.mp4",
                UrlWebsite = "https://www.ardmediathek.de/video/Y3JpZDovL2Rhc2Vyc3RlLmRlL2FiYzEyMw"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock
                .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            _videoParserMock
                .Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(new VideoInfo { Title = "TestTitle", Language = "deu" });

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mkv" });

            _originalVersionLanguageResolverMock
                .Setup(x => x.TryGetOriginalVersionLanguageAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string?)null);

            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            var originalVersion = jobs[0].DownloadItems.Single(i => i.SourceUrl.Contains("_originalversion_", StringComparison.Ordinal));
            Assert.Equal("eng", originalVersion.Language);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldUseGlobalOriginalLanguageDefault_WhenSubscriptionHasNone()
        {
            // Arrange
            var subscription = new Subscription
            {
                Name = "TestSub",
                Download = new DownloadSettings
                {
                    DetectUndetectedSecondaryAudio = true,
                },

                // The fallback is asked for, but the code itself is left empty on the subscription.
                Metadata = new MetadataSettings { UndefinedOriginalVersionHandling = UndefinedOriginalVersionHandling.UseFallbackLanguage }
            };
            var item = new ResultItem
            {
                Id = "123",
                Title = "TestTitle",
                UrlVideoHd = "http://test.com/video_sendeton_1080p.mp4",
                UrlWebsite = "https://www.ardmediathek.de/video/Y3JpZDovL2Rhc2Vyc3RlLmRlL2FiYzEyMw"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock
                .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            var videoInfo = new VideoInfo { Title = "TestTitle", Language = "deu" };
            _videoParserMock
                .Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mkv" });

            _originalVersionLanguageResolverMock
                .Setup(x => x.TryGetOriginalVersionLanguageAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string?)null);

            // The subscription itself sets no original language - the global default has to apply.
            var config = new PluginConfiguration
            {
                SubscriptionDefaults = new SubscriptionDefaults
                {
                    MetadataSettings = new MetadataSettings { OriginalLanguage = "eng" }
                }
            };
            _configurationProviderMock.Setup(x => x.ConfigurationOrNull).Returns(config);
            _configurationProviderMock.Setup(x => x.Configuration).Returns(config);

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            var originalVersion = jobs[0].DownloadItems.Single(i => i.SourceUrl.Contains("_originalversion_", StringComparison.Ordinal));
            Assert.Equal("eng", originalVersion.Language);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldNotCleanAudioTrackLabels_WhenDisabled()
        {
            // Arrange
            var subscription = new Subscription { Name = "TestSub" };
            var item = new ResultItem
            {
                Id = "123",
                Title = "TestTitle",
                UrlVideo = "http://test.com/video.mp4"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock
                .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            var videoInfo = new VideoInfo { Title = "TestTitle", Language = "deu" };
            _videoParserMock
                .Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mp4" });

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Single(jobs);
            Assert.False(jobs[0].DownloadItems.Single().CleanAudioTrackLabel);
        }

        [Fact]
        public async Task GetEligibleItemsAsync_ShouldResolveRealLanguage_ForApiDetectedOriginalVersionItem()
        {
            // Arrange - simulates an item MediathekViewWeb already returns as its own search
            // result (not one derived from a main video URL), whose title the parser only
            // recognized as a generic original-version marker (e.g. "(OV)"), leaving Language "und".
            var subscription = new Subscription { Name = "TestSub" };
            var item = new ResultItem
            {
                Id = "123",
                Title = "TestTitle (OV)",
                UrlVideo = "http://test.com/video.mp4",
                UrlWebsite = "https://www.ardmediathek.de/video/Y3JpZDovL2Rhc2Vyc3RlLmRlL2FiYzEyMw"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock
                .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            var videoInfo = new VideoInfo { Title = "TestTitle", Language = "und" };
            _videoParserMock
                .Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mp4" });

            _originalVersionLanguageResolverMock
                .Setup(x => x.TryGetOriginalVersionLanguageAsync(item.UrlWebsite, It.IsAny<CancellationToken>()))
                .ReturnsAsync("eng");

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Single(jobs);
            Assert.Equal("eng", videoInfo.Language);
        }

        [Fact]
        public async Task GetEligibleItemsAsync_ShouldKeepUndetermined_WhenNobodyNamesTheLanguage()
        {
            // Arrange
            var subscription = new Subscription
            {
                Name = "TestSub",
                Download = new DownloadSettings(),

                // Nothing to fall back on: the broadcaster is asked (it always is now) and comes up
                // empty, and the subscription asks for such tracks to stay "und".
                Metadata = new MetadataSettings { UndefinedOriginalVersionHandling = UndefinedOriginalVersionHandling.StoreAsUndetermined }
            };
            var item = new ResultItem
            {
                Id = "123",
                Title = "TestTitle (OV)",
                UrlVideo = "http://test.com/video.mp4",
                UrlWebsite = "https://www.ardmediathek.de/video/Y3JpZDovL2Rhc2Vyc3RlLmRlL2FiYzEyMw"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock
                .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            var videoInfo = new VideoInfo { Title = "TestTitle", Language = "und" };
            _videoParserMock
                .Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mp4" });

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Single(jobs);
            Assert.Equal("und", videoInfo.Language);
            _originalVersionLanguageResolverMock.Verify(
                x => x.TryGetOriginalVersionLanguageAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
                Times.AtLeastOnce);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldSkip_IfFoundLocally_AndEnhancedDetectionEnabled()
        {
            // Arrange
            var subscription = new Subscription
            {
                Name = "TestSub",
                Download = new DownloadSettings { EnhancedDuplicateDetection = true, SkipVideoQualityProbing = false }
            };
            var item = new ResultItem { Id = "456", Title = "ExistingTitle" };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            var videoInfo = new VideoInfo { Title = "ExistingTitle", Language = "deu" };
            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock.Setup(x => x.GetSubscriptionBaseDirectory(It.IsAny<Subscription>(), It.IsAny<DownloadContext>()))
                .Returns("/tmp/TestSub");

            // Simulate local cache containing this item
            var localCache = new LocalEpisodeCache();
            // VideoInfo defaults: SeasonNumber=null, EpisodeNumber=null, AbsoluteEpisodeNumber=null
            // But we can force match by setting absolute number
            videoInfo.AbsoluteEpisodeNumber = 100;
            localCache.Add(null, null, 100, "path/to/file.mp4", "deu");

            _localMediaScannerMock.Setup(x => x.ScanDirectory("/tmp/TestSub", "TestSub"))
               .Returns(localCache);

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Empty(jobs);
        }

        private LocalEpisodeCache SetUpRerun(Subscription subscription, string title, VideoInfo videoInfo, string videoUrl = "http://test.com/video.mp4")
        {
            var item = new ResultItem { Id = "rerun", Title = title, UrlVideo = videoUrl };
            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };
            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));
            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);
            _fileNameBuilderServiceMock.Setup(x => x.GetSubscriptionBaseDirectory(It.IsAny<Subscription>(), It.IsAny<DownloadContext>()))
                .Returns("/tmp/Bares");
            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp/Bares/Staffel 2024", MainFilePath = "/tmp/Bares/Staffel 2024/S2024E190 - Neu.mkv" });

            var localCache = new LocalEpisodeCache { AiredDates = new LocalAiredDates() };
            _localMediaScannerMock.Setup(x => x.ScanDirectory("/tmp/Bares", subscription.Name)).Returns(localCache);
            return localCache;
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldSkipRerun_WhenSameBroadcastDayIsOnDisk()
        {
            // Arrange: the rerun has a new title and number, the library has the episode from that day.
            var subscription = new Subscription
            {
                Name = "Bares",
                Download = new DownloadSettings { EnhancedDuplicateDetection = true, DetectDuplicatesByAirDate = true }
            };
            var cache = SetUpRerun(
                subscription,
                "Schulze & Schultze oder \"Der doppelte Horst\" - Die Trödel-Show vom 17. Oktober 2024",
                new VideoInfo { Title = "Schulze & Schultze", Language = "deu", SeasonNumber = 2024, EpisodeNumber = 190, IsShow = true });
            cache.AiredDates!.Add(new DateOnly(2024, 10, 17), "/tmp/Bares/Staffel 2024/S2024E187 - Schulze & Schultze.nfo");

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Empty(jobs);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldSkipRerun_WhenOnlyTheAddressDayIsOnDisk()
        {
            // Arrange: the title names a later rerun day, the video address the first broadcast.
            var subscription = new Subscription
            {
                Name = "Bares",
                Download = new DownloadSettings { EnhancedDuplicateDetection = true, DetectDuplicatesByAirDate = true }
            };
            var cache = SetUpRerun(
                subscription,
                "Bares für Rares vom 20. April 2024 - Die Trödel-Show mit Horst Lichter (S2023/E10)",
                new VideoInfo { Title = "Bares für Rares vom 20. April 2024", Language = "deu", SeasonNumber = 2023, EpisodeNumber = 10, IsShow = true },
                "https://nrodlzdf-a.akamaihd.net/none/zdf/23/01/230117_1505_sendung_bfr/2/230117_1505_sendung_bfr_6660k_p37v17.mp4");
            cache.Add(2023, 10, null, "/tmp/Bares/Staffel 2023/S2023E010 - Was soll das.mkv", "deu");
            cache.AiredDates!.Add(new DateOnly(2023, 1, 17), "/tmp/Bares/Staffel 2023/S2023E010 - Was soll das.mkv");

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Empty(jobs);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldDownloadRerun_WhenOnlyTheNumberIsTaken()
        {
            // Arrange: S2024E190 on disk is a different day's episode - the rerun is missing.
            var subscription = new Subscription
            {
                Name = "Bares",
                Download = new DownloadSettings { EnhancedDuplicateDetection = true, DetectDuplicatesByAirDate = true }
            };
            var cache = SetUpRerun(
                subscription,
                "Zwei Automaten in einem - Die Trödel-Show vom 18. Oktober 2024",
                new VideoInfo { Title = "Zwei Automaten in einem", Language = "deu", SeasonNumber = 2024, EpisodeNumber = 190, IsShow = true });
            cache.Add(2024, 190, null, "/tmp/Bares/Staffel 2024/S2024E190 - Andere Folge.mkv", "deu");
            cache.AiredDates!.Add(new DateOnly(2024, 10, 22), "/tmp/Bares/Staffel 2024/S2024E190 - Andere Folge.nfo");

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Single(jobs);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldStillSkipByNumber_WithoutAirDateOption()
        {
            // Arrange
            var subscription = new Subscription
            {
                Name = "Bares",
                Download = new DownloadSettings { EnhancedDuplicateDetection = true }
            };
            var cache = SetUpRerun(
                subscription,
                "Zwei Automaten in einem - Die Trödel-Show vom 18. Oktober 2024",
                new VideoInfo { Title = "Zwei Automaten in einem", Language = "deu", SeasonNumber = 2024, EpisodeNumber = 190, IsShow = true });
            cache.Add(2024, 190, null, "/tmp/Bares/Staffel 2024/S2024E190 - Andere Folge.mkv", "deu");

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Empty(jobs);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldFillInLanguagesBeforeReadingTheLibrary()
        {
            // Arrange: reading the library first and renaming afterwards left every later step
            // looking at the placeholder names, which is how a just-renamed track got downloaded
            // again.
            var subscription = new Subscription
            {
                Name = "TestSub",
                Download = new DownloadSettings { EnhancedDuplicateDetection = true },
                Metadata = new MetadataSettings { OriginalLanguage = "eng" }
            };

            var calls = new List<string>();

            _fileNameBuilderServiceMock
                .Setup(x => x.GetSubscriptionBaseDirectory(It.IsAny<Subscription>(), It.IsAny<DownloadContext>()))
                .Returns("/tmp/TestSub");

            _undefinedAudioLanguageBackfillMock
                .Setup(x => x.BackfillAsync("/tmp/TestSub", "eng", true, It.IsAny<IReadOnlyDictionary<string, string>?>(), It.IsAny<CancellationToken>()))
                .Callback(() => calls.Add("backfill"))
                .ReturnsAsync(2);

            _localMediaScannerMock
                .Setup(x => x.ScanDirectory("/tmp/TestSub", "TestSub"))
                .Callback(() => calls.Add("scan"))
                .Returns(new LocalEpisodeCache());

            var empty = new ResultChannels
            {
                Results = new Collection<ResultItem>(),
                QueryInfo = new QueryInfo { TotalResults = 0 }
            };
            _apiClientMock
                .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(empty.ToDto(new ApiQueryDto(), false));

            // Act
            await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Equal(new[] { "backfill", "scan" }, calls);

            // Renamed files make every remembered scan of that tree wrong, including the ones other
            // subscriptions are about to reuse.
            _localMediaScannerMock.Verify(x => x.InvalidateCache(), Times.Once);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldKeepTheScanCache_WhenTheBackfillChangedNothing()
        {
            var subscription = new Subscription
            {
                Name = "TestSub",
                Download = new DownloadSettings { EnhancedDuplicateDetection = true },
                Metadata = new MetadataSettings { OriginalLanguage = "eng" }
            };

            _fileNameBuilderServiceMock
                .Setup(x => x.GetSubscriptionBaseDirectory(It.IsAny<Subscription>(), It.IsAny<DownloadContext>()))
                .Returns("/tmp/TestSub");

            _undefinedAudioLanguageBackfillMock
                .Setup(x => x.BackfillAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<IReadOnlyDictionary<string, string>?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(0);

            _localMediaScannerMock
                .Setup(x => x.ScanDirectory("/tmp/TestSub", "TestSub"))
                .Returns(new LocalEpisodeCache());

            var empty = new ResultChannels
            {
                Results = new Collection<ResultItem>(),
                QueryInfo = new QueryInfo { TotalResults = 0 }
            };
            _apiClientMock
                .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(empty.ToDto(new ApiQueryDto(), false));

            // Act
            await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert: nothing moved, so throwing away a scan of the whole library buys nothing.
            _localMediaScannerMock.Verify(x => x.InvalidateCache(), Times.Never);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldAttachAudioToExistingEpisode_InsteadOfDownloadingASecondVideo()
        {
            // Arrange: S01E01 is already on disk in German; the English variant of the same episode
            // shows up in the search results. Without this feature that becomes a second video file
            // and Jellyfin shows the episode twice.
            var subscription = new Subscription
            {
                Name = "TestSub",
                Download = new DownloadSettings
                {
                    EnhancedDuplicateDetection = true,
                    AddAudioToExistingEpisodes = true
                }
            };
            var item = new ResultItem { Id = "456", Title = "Title", UrlVideo = "http://test.com/video.mp4" };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };
            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(new VideoInfo { Title = "Title", SeasonNumber = 1, EpisodeNumber = 1, Language = "eng" });

            _fileNameBuilderServiceMock.Setup(x => x.GetSubscriptionBaseDirectory(It.IsAny<Subscription>(), It.IsAny<DownloadContext>()))
                .Returns("/tmp/TestSub");

            var localCache = new LocalEpisodeCache();
            localCache.Add(1, 1, null, "/tmp/TestSub/S01E01 - Title.mkv", "deu");
            _localMediaScannerMock.Setup(x => x.ScanDirectory("/tmp/TestSub", "TestSub")).Returns(localCache);

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert: one audio-only item, written next to the existing video - no video download.
            Assert.Single(jobs);
            var downloadItem = Assert.Single(jobs[0].DownloadItems);
            Assert.Equal(DownloadType.AudioExtraction, downloadItem.JobType);
            Assert.Equal("/tmp/TestSub/S01E01 - Title.eng.mka", downloadItem.DestinationPath);
            Assert.Equal("eng", downloadItem.Language);
        }

        [Theory]
        [InlineData(true, "/tmp/TestSub/S01E01 - Title [AD].deu.mka")]
        [InlineData(false, "/tmp/TestSub/S01E01 - Title.deu.mka")]
        public async Task GetJobsForSubscriptionAsync_ShouldAttachAccessibleAudio_ToExistingEpisodeInTheSameLanguage(bool audioDescription, string expectedPath)
        {
            // Arrange: the German episode is on disk; its audio description / "klare Sprache" version
            // shows up - the same episode number and the same language, but another track.
            var subscription = new Subscription
            {
                Name = "TestSub",
                Download = new DownloadSettings { EnhancedDuplicateDetection = true },
                Accessibility = new AccessibilitySettings
                {
                    AllowAudioDescription = true,
                    DownloadClearSpeech = true,
                    AddAudioDescriptionToExistingEpisodes = true,
                    AddClearSpeechToExistingEpisodes = true
                }
            };
            var item = new ResultItem { Id = "789", Title = "Title", UrlVideo = "http://test.com/video_ad.mp4" };
            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };
            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));
            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(new VideoInfo { Title = "Title", SeasonNumber = 1, EpisodeNumber = 1, Language = "deu", HasAudiodescription = audioDescription, HasClearLanguage = !audioDescription });
            _fileNameBuilderServiceMock.Setup(x => x.GetSubscriptionBaseDirectory(It.IsAny<Subscription>(), It.IsAny<DownloadContext>()))
                .Returns("/tmp/TestSub");
            var localCache = new LocalEpisodeCache();
            localCache.Add(1, 1, null, "/tmp/TestSub/S01E01 - Title.mkv", "deu");
            _localMediaScannerMock.Setup(x => x.ScanDirectory("/tmp/TestSub", "TestSub")).Returns(localCache);

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            var job = Assert.Single(jobs);
            var downloadItem = Assert.Single(job.DownloadItems);
            Assert.Equal(DownloadType.AudioExtraction, downloadItem.JobType);
            Assert.Equal(expectedPath, downloadItem.DestinationPath);
            Assert.Equal(audioDescription, downloadItem.IsAudioDescription);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldSkipAudioDescription_WhenItsTrackIsAlreadyNextToTheEpisode()
        {
            // Arrange
            var dir = Path.Combine(Path.GetTempPath(), $"ad_{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "S01E01 - Title [AD].deu.mka"), "ad");
            try
            {
                var subscription = new Subscription
                {
                    Name = "TestSub",
                    Download = new DownloadSettings { EnhancedDuplicateDetection = true },
                    Accessibility = new AccessibilitySettings { AllowAudioDescription = true, AddAudioDescriptionToExistingEpisodes = true }
                };
                var item = new ResultItem { Id = "789", Title = "Title", UrlVideo = "http://test.com/video_ad.mp4" };
                var resultChannels = new ResultChannels
                {
                    Results = new Collection<ResultItem> { item },
                    QueryInfo = new QueryInfo { TotalResults = 1 }
                };
                _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));
                _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                    .Returns(new VideoInfo { Title = "Title", SeasonNumber = 1, EpisodeNumber = 1, Language = "deu", HasAudiodescription = true });
                _fileNameBuilderServiceMock.Setup(x => x.GetSubscriptionBaseDirectory(It.IsAny<Subscription>(), It.IsAny<DownloadContext>()))
                    .Returns(dir);
                var localCache = new LocalEpisodeCache();
                localCache.Add(1, 1, null, Path.Combine(dir, "S01E01 - Title.mkv"), "deu");
                localCache.Add(1, 1, null, Path.Combine(dir, "S01E01 - Title [AD].deu.mka"), "deu", isSidecarAudio: true);
                _localMediaScannerMock.Setup(x => x.ScanDirectory(dir, "TestSub")).Returns(localCache);

                // Act
                var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

                // Assert
                Assert.Empty(jobs);
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldAppendGermanBroadcastTime_NotUtc()
        {
            // Arrange: 18:15 UTC on 5 July is 20:15 in Germany (summer time).
            var subscription = new Subscription
            {
                Name = "TestSub",
                Metadata = new MetadataSettings { AppendDateToTitle = true, AppendTimeToTitle = true }
            };
            var item = new ResultItem
            {
                Id = "1",
                Title = "Nachrichten",
                UrlVideo = "http://test.com/video.mp4",
                Timestamp = new DateTimeOffset(2024, 7, 5, 18, 15, 0, TimeSpan.Zero).ToUnixTimeSeconds()
            };
            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };
            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));
            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(new VideoInfo { Title = "Nachrichten", Language = "deu" });

            // Act
            var eligible = new List<(ResultItemDto Item, VideoInfo VideoInfo)>();
            await foreach (var entry in _processor.GetEligibleItemsAsync(subscription, CancellationToken.None))
            {
                eligible.Add(entry);
            }

            // Assert
            var (_, info) = Assert.Single(eligible);
            Assert.Equal("Nachrichten - 2024-07-05 20-15", info.Title);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldNotReAttachAudio_WhenThatLanguageIsAlreadyPresent()
        {
            // Arrange: an earlier run already attached the English track.
            var subscription = new Subscription
            {
                Name = "TestSub",
                Download = new DownloadSettings
                {
                    EnhancedDuplicateDetection = true,
                    AddAudioToExistingEpisodes = true
                }
            };
            var item = new ResultItem { Id = "456", Title = "Title", UrlVideo = "http://test.com/video.mp4" };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };
            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(new VideoInfo { Title = "Title", SeasonNumber = 1, EpisodeNumber = 1, Language = "eng" });

            _fileNameBuilderServiceMock.Setup(x => x.GetSubscriptionBaseDirectory(It.IsAny<Subscription>(), It.IsAny<DownloadContext>()))
                .Returns("/tmp/TestSub");

            var localCache = new LocalEpisodeCache();
            localCache.Add(1, 1, null, "/tmp/TestSub/S01E01 - Title.mkv", "deu");
            localCache.Add(1, 1, null, "/tmp/TestSub/S01E01 - Title.eng.mka", "eng", isSidecarAudio: true);
            _localMediaScannerMock.Setup(x => x.ScanDirectory("/tmp/TestSub", "TestSub")).Returns(localCache);

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert: the exact-language duplicate check already drops it - nothing to do.
            Assert.Empty(jobs);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldDownloadTheGermanVideo_InPlaceOfAForeignOne_KeepingItsAudio()
        {
            // Arrange: S01E01 is on disk only in English; the German version shows up.
            var dir = Path.Combine(Path.GetTempPath(), $"foreign_{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            var english = Path.Combine(dir, "S01E01 - Title.eng.mkv");
            var german = Path.Combine(dir, "S01E01 - Title.mkv");
            File.WriteAllText(english, "english");
            try
            {
                var subscription = new Subscription
                {
                    Name = "TestSub",
                    Download = new DownloadSettings { EnhancedDuplicateDetection = true, AddAudioToExistingEpisodes = true }
                };
                var item = new ResultItem { Id = "456", Title = "Title", UrlVideo = "http://test.com/video.mp4" };
                var resultChannels = new ResultChannels
                {
                    Results = new Collection<ResultItem> { item },
                    QueryInfo = new QueryInfo { TotalResults = 1 }
                };
                _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));
                _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                    .Returns(new VideoInfo { Title = "Title", SeasonNumber = 1, EpisodeNumber = 1, Language = "deu" });
                _fileNameBuilderServiceMock.Setup(x => x.GetSubscriptionBaseDirectory(It.IsAny<Subscription>(), It.IsAny<DownloadContext>()))
                    .Returns(dir);
                _fileNameBuilderServiceMock
                    .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                    .Returns(new DownloadPaths { DirectoryPath = dir, MainFilePath = german, MainType = FileType.Video, NfoFilePath = Path.ChangeExtension(german, ".nfo") });
                var localCache = new LocalEpisodeCache();
                localCache.Add(1, 1, null, english, "eng");
                _localMediaScannerMock.Setup(x => x.ScanDirectory(dir, "TestSub")).Returns(localCache);

                // Act
                var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

                // Assert: the German video, plus the English audio taken from the file on disk.
                var job = Assert.Single(jobs);
                Assert.Equal(english, job.ReplacesForeignVideo);
                Assert.Collection(
                    job.DownloadItems,
                    video =>
                    {
                        Assert.Equal(DownloadType.FFmpegDownload, video.JobType);
                        Assert.Equal(german, video.DestinationPath);
                    },
                    audio =>
                    {
                        Assert.Equal(DownloadType.AudioExtraction, audio.JobType);
                        Assert.Equal(english, audio.SourceUrl);
                        Assert.Equal("eng", audio.Language);
                    });
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldDownloadAFullVideo_WhenAttachingIsDisabled()
        {
            // Arrange: same situation, feature off - the previous behaviour must be unchanged.
            var subscription = new Subscription
            {
                Name = "TestSub",
                Download = new DownloadSettings { EnhancedDuplicateDetection = true }
            };
            var item = new ResultItem { Id = "456", Title = "Title", UrlVideo = "http://test.com/video.mp4" };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };
            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(new VideoInfo { Title = "Title", SeasonNumber = 1, EpisodeNumber = 1, Language = "deu" });

            _fileNameBuilderServiceMock.Setup(x => x.GetSubscriptionBaseDirectory(It.IsAny<Subscription>(), It.IsAny<DownloadContext>()))
                .Returns("/tmp/TestSub");
            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mp4" });

            var localCache = new LocalEpisodeCache();
            localCache.Add(1, 1, null, "/tmp/TestSub/S01E01 - Title.mkv", "eng");
            _localMediaScannerMock.Setup(x => x.ScanDirectory("/tmp/TestSub", "TestSub")).Returns(localCache);

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Single(jobs);
            Assert.Equal(DownloadType.FFmpegDownload, jobs[0].DownloadItems.First().JobType);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldSkipAFilmAlreadyOnDisk_EvenThoughItHasNoEpisodeNumbering()
        {
            // Arrange: a film. Its title yields no season, episode or absolute number, so it never
            // enters the numbering indexes and duplicate detection could not see it at all - on a
            // real library that was 945 of 952 scanned files under the film root. The file is
            // already on disk, put there by an earlier run or by another subscription pointing at
            // the same folder (history is per subscription, so that one's rows are invisible here).
            var subscription = new Subscription
            {
                Id = Guid.NewGuid(),
                Name = "Filme",
                Download = new DownloadSettings { EnhancedDuplicateDetection = true }
            };
            var item = new ResultItem { Id = "456", Title = "Match Point", UrlVideo = "http://test.com/video.mp4" };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };
            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(new VideoInfo { Title = "Match Point", Language = "deu" });

            _fileNameBuilderServiceMock.Setup(x => x.GetSubscriptionBaseDirectory(It.IsAny<Subscription>(), It.IsAny<DownloadContext>()))
                .Returns("/media/Filme");
            _fileNameBuilderServiceMock.Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths
                {
                    DirectoryPath = "/media/Filme/Match Point",
                    MainFilePath = "/media/Filme/Match Point/Match Point.mkv",
                    SubtitleFilePath = "/media/Filme/Match Point/Match Point.ttml",
                    NfoFilePath = "/media/Filme/Match Point/Match Point.nfo",
                    MainType = FileType.Video
                });

            // The scan sees the file but cannot number it - exactly the case the numbering indexes
            // miss.
            var localCache = new LocalEpisodeCache();
            localCache.AddFile("/media/Filme/Match Point/Match Point.mkv");
            _localMediaScannerMock.Setup(x => x.ScanDirectory("/media/Filme", "Filme")).Returns(localCache);

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert: no job at all. Previously one was built and queued, and only the download
            // manager's per-item File.Exists check stopped the bytes - after the fact, and without
            // recording anything, so the same item came back on every run.
            Assert.Empty(jobs);

            // And it is recorded, so the next run does not have to touch the disk to know.
            _downloadHistoryRepositoryMock.Verify(
                x => x.AddAsync(
                    string.Empty,
                    "456",
                    subscription.Id,
                    "/media/Filme/Match Point/Match Point.mkv",
                    "Match Point",
                    "deu"),
                Times.Once());
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldNotQueueTheSameFileTwice_WhenTwoSubscriptionsShareATargetFolder()
        {
            // Arrange: two subscriptions pointing at the same folder, both matching the same film -
            // in a real log three subscriptions pointed at /media/Filme and "Match Point" was queued
            // twice, eight minutes apart. Neither can see the other's history rows (those are kept
            // per subscription) and the file does not exist yet, so nothing used to stop the second
            // one. The scanner hands both runs the same picture of the folder, which is where the
            // first job's claim on the path becomes visible to the second.
            var first = new Subscription
            {
                Id = Guid.NewGuid(),
                Name = "Filme",
                Download = new DownloadSettings { EnhancedDuplicateDetection = true }
            };
            var second = new Subscription
            {
                Id = Guid.NewGuid(),
                Name = "Filme",
                Download = new DownloadSettings { EnhancedDuplicateDetection = true }
            };
            var item = new ResultItem { Id = "456", Title = "Match Point", UrlVideo = "http://test.com/video.mp4" };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };
            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(new VideoInfo { Title = "Match Point", Language = "deu" });

            _fileNameBuilderServiceMock.Setup(x => x.GetSubscriptionBaseDirectory(It.IsAny<Subscription>(), It.IsAny<DownloadContext>()))
                .Returns("/media/Filme");
            _fileNameBuilderServiceMock.Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths
                {
                    DirectoryPath = "/media/Filme/Match Point",
                    MainFilePath = "/media/Filme/Match Point/Match Point.mkv",
                    SubtitleFilePath = "/media/Filme/Match Point/Match Point.ttml",
                    NfoFilePath = "/media/Filme/Match Point/Match Point.nfo",
                    MainType = FileType.Video
                });

            // One instance for both calls - this is what the scanner's own cache does for two
            // subscriptions reading the same folder in one run.
            var sharedCache = new LocalEpisodeCache();
            _localMediaScannerMock.Setup(x => x.ScanDirectory("/media/Filme", "Filme")).Returns(sharedCache);

            // Act
            var firstJobs = await _processor.GetJobsForSubscriptionAsync(first, false, CancellationToken.None);
            var secondJobs = await _processor.GetJobsForSubscriptionAsync(second, false, CancellationToken.None);

            // Assert
            Assert.Single(firstJobs);
            Assert.Empty(secondJobs);

            // And nothing is written to history for the second one: the file is not there yet, it is
            // only planned. Recording a plan as a finished download would tell every later run that
            // a file exists which nobody ever wrote, should the first job fail.
            _downloadHistoryRepositoryMock.Verify(
                x => x.AddAsync(It.IsAny<string>(), It.IsAny<string>(), second.Id, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()),
                Times.Never());
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldNotAddTwoItemsWritingTheSameFile()
        {
            // Arrange: an original-version track and a clear-speech track, both German. Neither
            // carries a name tag - only audio description does - so both resolve to the very same
            // ".deu.mka". In a real log this happened to every film with an English track: two
            // identical AudioExtraction items, the second re-fetching what the first just wrote and
            // adding a second, identical history row.
            var subscription = new Subscription
            {
                Name = "TestSub",
                Download = new DownloadSettings { DetectUndetectedSecondaryAudio = true },
                Accessibility = new AccessibilitySettings
                {
                    AllowAudioDescription = false,
                    DownloadClearSpeech = true,
                    DetectUndetectedClearSpeech = true,
                }
            };
            var item = new ResultItem
            {
                Id = "123",
                Title = "TestTitle",
                UrlVideoHd = "http://test.com/video_sendeton_1080p.mp4",
                UrlWebsite = "https://www.ardmediathek.de/video/Y3JpZDovL2Rhc2Vyc3RlLmRlL2FiYzEyMw"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };
            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(new VideoInfo { Title = "TestTitle", Language = "deu" });

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mkv" });

            // A German original version - so it collides with the clear-speech track instead of
            // landing on its own ".eng.mka".
            _originalVersionLanguageResolverMock
                .Setup(x => x.TryGetOriginalVersionLanguageAsync(item.UrlWebsite, It.IsAny<CancellationToken>()))
                .ReturnsAsync("deu");

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert: the main video plus exactly one track, not two writing the same file.
            Assert.Single(jobs);
            var items = jobs[0].DownloadItems.ToList();
            Assert.Equal(2, items.Count);
            Assert.Equal(
                items.Select(i => i.DestinationPath).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                items.Count);
            Assert.Single(items, i => i.DestinationPath == "/tmp/video.deu.mka");
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldStillDownloadAFilm_WhenTheTargetPathIsFree()
        {
            // Arrange: the counterpart - the scan saw *other* files in the same folder, but not the
            // one this item would be written to. A path check that matched too eagerly here would
            // silently stop new films from ever being downloaded.
            var subscription = new Subscription
            {
                Id = Guid.NewGuid(),
                Name = "Filme",
                Download = new DownloadSettings { EnhancedDuplicateDetection = true }
            };
            var item = new ResultItem { Id = "789", Title = "Old Henry", UrlVideo = "http://test.com/video.mp4" };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };
            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(new VideoInfo { Title = "Old Henry", Language = "deu" });

            _fileNameBuilderServiceMock.Setup(x => x.GetSubscriptionBaseDirectory(It.IsAny<Subscription>(), It.IsAny<DownloadContext>()))
                .Returns("/media/Filme");
            _fileNameBuilderServiceMock.Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths
                {
                    DirectoryPath = "/media/Filme/Old Henry",
                    MainFilePath = "/media/Filme/Old Henry/Old Henry.mkv",
                    SubtitleFilePath = "/media/Filme/Old Henry/Old Henry.ttml",
                    NfoFilePath = "/media/Filme/Old Henry/Old Henry.nfo",
                    MainType = FileType.Video
                });

            var localCache = new LocalEpisodeCache();
            localCache.AddFile("/media/Filme/Match Point/Match Point.mkv");
            _localMediaScannerMock.Setup(x => x.ScanDirectory("/media/Filme", "Filme")).Returns(localCache);

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Single(jobs);
            Assert.Equal("/media/Filme/Old Henry/Old Henry.mkv", jobs[0].DownloadItems.First().DestinationPath);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldNotReAddHistory_IfFoundLocally_AndAlreadyRecorded()
        {
            // Arrange: an item that was already backfilled into history on a previous run (e.g. an
            // Audiodeskription track downloaded before "AllowAudioDescription" was turned off). A
            // subsequent subscription run - manual "Process" click, scheduled run, whatever - still
            // sees it via local duplicate detection and must not touch history again: doing so would
            // insert a fresh row with "now" as the timestamp, making the item jump back to the top of
            // "Download Verlauf" as if it had just been downloaded, even though nothing happened.
            var subscription = new Subscription
            {
                Id = Guid.NewGuid(),
                Name = "TestSub",
                Download = new DownloadSettings { EnhancedDuplicateDetection = true }
            };
            var item = new ResultItem { Id = "456", Title = "ExistingTitle" };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            var videoInfo = new VideoInfo { Title = "ExistingTitle", Language = "deu", AbsoluteEpisodeNumber = 100 };
            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock.Setup(x => x.GetSubscriptionBaseDirectory(It.IsAny<Subscription>(), It.IsAny<DownloadContext>()))
                .Returns("/tmp/TestSub");

            var localCache = new LocalEpisodeCache();
            localCache.Add(null, null, 100, "path/to/file.mp4", "deu");
            _localMediaScannerMock.Setup(x => x.ScanDirectory("/tmp/TestSub", "TestSub"))
               .Returns(localCache);

            // Already backfilled by an earlier run.
            _downloadHistoryRepositoryMock
                .Setup(x => x.ExistsByItemIdAndSubscriptionIdAsync("456", subscription.Id))
                .ReturnsAsync(true);

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Empty(jobs);
            _downloadHistoryRepositoryMock.Verify(
                x => x.AddAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()),
                Times.Never);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldSkip_AudioDescription_IfDisabled()
        {
            // Arrange
            var subscription = new Subscription
            {
                Name = "TestSub",
                Accessibility = new AccessibilitySettings { AllowAudioDescription = false }
            };
            var item = new ResultItem { Id = "123", Title = "AD Content" };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };
            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            var videoInfo = new VideoInfo { Title = "AD Content", HasAudiodescription = true };
            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Empty(jobs);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldSkip_RecognizedSeriesEpisode_WhenExcludeSeriesEnabled()
        {
            // Arrange
            var subscription = new Subscription
            {
                Name = "TestSub",
                Series = new SeriesSettings { ExcludeSeries = true }
            };
            var item = new ResultItem { Id = "123", Title = "Some Show S01E02" };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };
            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            var videoInfo = new VideoInfo { Title = "Some Show S01E02", IsShow = true };
            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Empty(jobs);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldKeepItem_WhenExcludeSeriesEnabled_AndItemIsNotAShow()
        {
            // Arrange
            var subscription = new Subscription
            {
                Name = "TestSub",
                Series = new SeriesSettings { ExcludeSeries = true }
            };
            var item = new ResultItem
            {
                Id = "123",
                Title = "Some Movie",
                UrlVideo = "http://test.com/video.mp4"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };
            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            var videoInfo = new VideoInfo { Title = "Some Movie", IsShow = false };
            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mp4" });

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Single(jobs);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldSkip_AbsoluteOnlyEpisode_WhenAbsoluteNumberingDisallowed()
        {
            // Arrange
            var subscription = new Subscription
            {
                Name = "TestSub",
                Series = new SeriesSettings { EnforceSeriesParsing = true, AllowAbsoluteEpisodeNumbering = false }
            };
            var item = new ResultItem { Id = "123", Title = "Some Show - Episode 5", UrlVideo = "http://test.com/video.mp4" };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };
            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            // Recognized as a show, but only via an absolute episode number - no season/episode pair.
            var videoInfo = new VideoInfo { Title = "Some Show", IsShow = true, AbsoluteEpisodeNumber = 5 };
            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Empty(jobs);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldKeep_AbsoluteOnlyEpisode_WhenAbsoluteNumberingAllowed()
        {
            // Arrange
            var subscription = new Subscription
            {
                Name = "TestSub",
                Series = new SeriesSettings { EnforceSeriesParsing = true, AllowAbsoluteEpisodeNumbering = true }
            };
            var item = new ResultItem { Id = "123", Title = "Some Show - Episode 5", UrlVideo = "http://test.com/video.mp4" };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };
            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            var videoInfo = new VideoInfo { Title = "Some Show", IsShow = true, AbsoluteEpisodeNumber = 5 };
            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mp4" });

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Single(jobs);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldKeep_ProperlyNumberedEpisode_WhenAbsoluteNumberingDisallowed()
        {
            // Arrange: a real S/E match must never be caught by the absolute-numbering rejection.
            var subscription = new Subscription
            {
                Name = "TestSub",
                Series = new SeriesSettings { EnforceSeriesParsing = true, AllowAbsoluteEpisodeNumbering = false }
            };
            var item = new ResultItem { Id = "123", Title = "Some Show S01E05", UrlVideo = "http://test.com/video.mp4" };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };
            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            var videoInfo = new VideoInfo { Title = "Some Show", IsShow = true, SeasonNumber = 1, EpisodeNumber = 5 };
            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mp4" });

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Single(jobs);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldKeep_DateTitledShow_WhenAbsoluteNumberingDisallowed()
        {
            // Arrange: the parser also flags date-titled items as shows as a last resort. Those have
            // no absolute number, so the absolute-numbering rejection must leave them alone.
            var subscription = new Subscription
            {
                Name = "TestSub",
                Series = new SeriesSettings { EnforceSeriesParsing = true, AllowAbsoluteEpisodeNumbering = false }
            };
            var item = new ResultItem { Id = "123", Title = "Tagesschau 27.08.2026", UrlVideo = "http://test.com/video.mp4" };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };
            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            var videoInfo = new VideoInfo { Title = "Tagesschau", IsShow = true };
            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mp4" });

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Single(jobs);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldCreateSubtitleJob_WhenEnabled()
        {
            // Arrange
            var subscription = new Subscription { Name = "TestSub" };
            var item = new ResultItem
            {
                Id = "123",
                UrlVideo = "http://video.mp4",
                UrlSubtitle = "http://subs.ttml"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };
            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            var videoInfo = new VideoInfo { Title = "Test", Language = "deu" };
            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/v.mp4", SubtitleFilePath = "/tmp/s.ttml" });

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, true, CancellationToken.None);

            // Assert
            Assert.Single(jobs);
            var job = jobs[0];
            Assert.Equal(2, job.DownloadItems.Count); // Video + Subtitle
            Assert.Contains(job.DownloadItems, d => d.JobType == DownloadType.SubtitleDownload && d.SourceUrl == "http://subs.ttml");
        }

        private void SetUpArteItemWithStreamSubtitles()
        {
            var item = new ResultItem
            {
                Id = "arte-1",
                Title = "Life on Mars (1/8)",
                UrlVideo = "https://manifest-arte.akamaized.net/112349-001-A.m3u8",
                UrlSubtitle = "https://arte-cmafhls.akamaized.net/medias/112349-001-A_st_VO-FRA.vtt"
            };
            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ResultChannels
                {
                    Results = new Collection<ResultItem> { item },
                    QueryInfo = new QueryInfo { TotalResults = 1 }
                }.ToDto(new ApiQueryDto(), false));

            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(new VideoInfo { Title = "Life on Mars", Language = "deu" });
            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/Life on Mars.mkv", SubtitleFilePath = "/tmp/Life on Mars.deu.ttml" });

            var tracks = new[]
            {
                new HlsSubtitleTrack("deu", "Deutsch (automatische Untertitel)", true, false, "https://cdn/VA-ALL.m3u8"),
                new HlsSubtitleTrack("deu", "Deutsch (Für Gehörlose und Schwerhörige)", false, true, "https://cdn/VA-MAL.m3u8"),
                new HlsSubtitleTrack("fra", "Französisch", false, false, "https://cdn/VO-FRA.m3u8"),
                new HlsSubtitleTrack("pol", "Polnisch", false, false, "https://cdn/VO-POL.m3u8"),
            };
            _subtitleTrackReaderMock
                .Setup(x => x.GetSubtitleTracksAsync("https://manifest-arte.akamaized.net/112349-001-A.m3u8", It.IsAny<CancellationToken>()))
                .ReturnsAsync(tracks);
            _subtitleTrackReaderMock
                .Setup(x => x.ResolveSubtitleFileUrlAsync(It.IsAny<HlsSubtitleTrack>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((HlsSubtitleTrack t, CancellationToken _) => t.PlaylistUrl.Replace(".m3u8", ".vtt", StringComparison.Ordinal));
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldTakeStreamSubtitlesInTheAudioLanguage_AndLeaveOutMediathekViewsOwn()
        {
            // Arrange: arte lists several subtitle tracks in its stream; MediathekView's single file is
            // one of them (here a French one that would have been stored as German).
            SetUpArteItemWithStreamSubtitles();
            var subscription = new Subscription { Name = "Life on Mars" };

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, true, CancellationToken.None);

            // Assert
            var subtitles = Assert.Single(jobs).DownloadItems
                .Where(d => d.JobType == DownloadType.SubtitleDownload)
                .Select(d => (d.DestinationPath, d.SourceUrl))
                .OrderBy(d => d.DestinationPath, StringComparer.Ordinal)
                .ToList();
            Assert.Equal(
                new[]
                {
                    ("/tmp/Life on Mars.deu.forced.vtt", "https://cdn/VA-ALL.vtt"),
                    ("/tmp/Life on Mars.deu.sdh.vtt", "https://cdn/VA-MAL.vtt"),
                },
                subtitles);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldAlsoTakeTheAdditionalSubtitleLanguages_WhenSelected()
        {
            // Arrange
            SetUpArteItemWithStreamSubtitles();
            var subscription = new Subscription
            {
                Name = "Life on Mars",
                Download = new DownloadSettings
                {
                    SubtitleLanguageMode = SubtitleLanguageMode.AudioAndSelectedLanguages,
                    AdditionalSubtitleLanguages = "fr, eng"
                }
            };

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, true, CancellationToken.None);

            // Assert
            var paths = Assert.Single(jobs).DownloadItems
                .Where(d => d.JobType == DownloadType.SubtitleDownload)
                .Select(d => d.DestinationPath)
                .ToList();
            Assert.Contains("/tmp/Life on Mars.fra.vtt", paths);
            Assert.DoesNotContain("/tmp/Life on Mars.pol.vtt", paths);
            Assert.Equal(3, paths.Count);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldLeaveOutHearingImpairedSubtitles_WhenSwitchedOffInAccessibility()
        {
            // Arrange
            SetUpArteItemWithStreamSubtitles();
            var subscription = new Subscription
            {
                Name = "Life on Mars",
                Accessibility = new AccessibilitySettings { DownloadHearingImpairedSubtitles = false }
            };

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, true, CancellationToken.None);

            // Assert
            var paths = Assert.Single(jobs).DownloadItems
                .Where(d => d.JobType == DownloadType.SubtitleDownload)
                .Select(d => d.DestinationPath);
            Assert.Equal(new[] { "/tmp/Life on Mars.deu.forced.vtt" }, paths);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldNotReadStreamSubtitles_WhenSubtitlesAreOff()
        {
            // Arrange
            SetUpArteItemWithStreamSubtitles();
            var subscription = new Subscription { Name = "Life on Mars" };

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.DoesNotContain(Assert.Single(jobs).DownloadItems, d => d.JobType == DownloadType.SubtitleDownload);
            _subtitleTrackReaderMock.Verify(
                x => x.GetSubtitleTracksAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
                Times.Never());
        }

        private static Mock<IUrlValidationService> CreateSubtitleUrlValidation()
        {
            // Every derived WebVTT address exists unless a test says otherwise.
            var mock = new Mock<IUrlValidationService>();
            mock.Setup(x => x.ValidateUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
            return mock;
        }

        private void SetUpItemWithMediathekViewSubtitle(string subtitleUrl, string website)
        {
            var item = new ResultItem
            {
                Id = "sub-1",
                Title = "Film",
                UrlVideo = "https://media.example/film.mp4",
                UrlSubtitle = subtitleUrl,
                UrlWebsite = website
            };
            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ResultChannels
                {
                    Results = new Collection<ResultItem> { item },
                    QueryInfo = new QueryInfo { TotalResults = 1 }
                }.ToDto(new ApiQueryDto(), false));
            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(new VideoInfo { Title = "Film", Language = "deu" });
            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/Film.mkv", SubtitleFilePath = "/tmp/Film.deu.ttml" });
        }

        private static string[] SubtitlePaths(List<DownloadJob> jobs) => Assert.Single(jobs).DownloadItems
            .Where(d => d.JobType == DownloadType.SubtitleDownload)
            .Select(d => d.DestinationPath)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToArray();

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldNameZdfSubtitlesForTheHardOfHearing_AsSdh()
        {
            // Arrange
            SetUpItemWithMediathekViewSubtitle(
                "https://utstreaming.zdf.de/mtt/zdf/26/12/film/3/F1055381_hoh_deu_Film_080413.xml",
                "https://www.zdf.de/filme/film-100.html");
            var subscription = new Subscription { Name = "Filme" };

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, true, CancellationToken.None);

            // Assert: the TTML copy of the same subtitle is left out - Jellyfin cannot read it.
            Assert.Equal(new[] { "/tmp/Film.deu.sdh.vtt" }, SubtitlePaths(jobs));
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldKeepTheTtmlCopy_WhenSwitchedOn()
        {
            // Arrange
            SetUpItemWithMediathekViewSubtitle(
                "https://utstreaming.zdf.de/mtt/zdf/26/12/film/3/F1055381_hoh_deu_Film_080413.xml",
                "https://www.zdf.de/filme/film-100.html");
            var subscription = new Subscription { Name = "Filme", Download = new DownloadSettings { SkipTtmlSubtitles = false } };

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, true, CancellationToken.None);

            // Assert
            Assert.Equal(new[] { "/tmp/Film.deu.sdh.ttml", "/tmp/Film.deu.sdh.vtt" }, SubtitlePaths(jobs));
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldLeaveOutZdfSubtitlesForTheHardOfHearing_WhenSwitchedOff()
        {
            // Arrange
            SetUpItemWithMediathekViewSubtitle(
                "https://utstreaming.zdf.de/mtt/zdf/26/12/film/3/F1055381_hoh_deu_Film_080413.xml",
                "https://www.zdf.de/filme/film-100.html");
            var subscription = new Subscription
            {
                Name = "Filme",
                Accessibility = new AccessibilitySettings { DownloadHearingImpairedSubtitles = false }
            };

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, true, CancellationToken.None);

            // Assert
            Assert.Empty(SubtitlePaths(jobs));
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldTakeEveryArdSubtitleTrack_WithItsKind()
        {
            // Arrange: MediathekView passes on only ARD's first subtitle entry; the page-gateway has them all.
            const string Page = "https://www.ardmediathek.de/video/film/Y3JpZDovL2FydGUudHYvcHVibGljYXRpb24vMTM0NDM5LTAwMC1B";
            SetUpItemWithMediathekViewSubtitle("https://api.ardmediathek.de/player-service/subtitle/ebutt/urn:ard:subtitle:c3", Page);
            _ardSubtitleTrackReaderMock
                .Setup(x => x.GetSubtitleTracksAsync(Page, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new[]
                {
                    new ArdSubtitleTrack("deu", false, false, "https://api.ardmediathek.de/player-service/subtitle/webvtt/urn:ard:subtitle:a1.vtt"),
                    new ArdSubtitleTrack("deu", true, false, "https://api.ardmediathek.de/player-service/subtitle/ebutt/urn:ard:subtitle:c3"),
                    new ArdSubtitleTrack("fra", false, false, "https://api.ardmediathek.de/player-service/subtitle/webvtt/urn:ard:subtitle:f4.vtt"),
                });
            var subscription = new Subscription { Name = "Filme" };

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, true, CancellationToken.None);

            // Assert
            Assert.Equal(new[] { "/tmp/Film.deu.forced.ttml", "/tmp/Film.deu.vtt" }, SubtitlePaths(jobs));
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldKeepAnUnmarkedSubtitle_AsBefore()
        {
            // Arrange: a broadcaster that tells nothing about its subtitle - still downloaded, old name.
            SetUpItemWithMediathekViewSubtitle("https://www.kika.de/sub/film.xml", "https://www.kika.de/film");
            var subscription = new Subscription
            {
                Name = "Filme",
                Accessibility = new AccessibilitySettings { DownloadHearingImpairedSubtitles = false }
            };

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, true, CancellationToken.None);

            // Assert: as WebVTT - the TTML copy of the same subtitle is left out.
            Assert.Equal(new[] { "/tmp/Film.deu.vtt" }, SubtitlePaths(jobs));
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldKeepTheTtml_WhenTheBroadcasterHasNoWebVttOfIt()
        {
            // Arrange: the WebVTT address derived from the TTML one does not exist.
            SetUpItemWithMediathekViewSubtitle("https://www.kika.de/sub/film.xml", "https://www.kika.de/film");
            _subtitleUrlValidationMock.Setup(x => x.ValidateUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);
            var subscription = new Subscription { Name = "Filme" };

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, true, CancellationToken.None);

            // Assert
            Assert.Contains("/tmp/Film.deu.ttml", SubtitlePaths(jobs));
        }

        [Theory]
        [InlineData(true, 1)]
        [InlineData(false, 0)]
        public async Task GetJobsForSubscriptionAsync_ShouldOfferDownloadedItemsForAQualityUpgrade_OnlyWhenSwitchedOn(bool upgradeQuality, int expectedJobs)
        {
            // Arrange: the item is in the download history, so it is no new download.
            var item = new ResultItem { Id = "bond-colt", Title = "Bond", UrlVideo = "https://media.example/bond_808k.mp4" };
            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ResultChannels
                {
                    Results = new Collection<ResultItem> { item },
                    QueryInfo = new QueryInfo { TotalResults = 1 }
                }.ToDto(new ApiQueryDto(), false));
            var subscription = new Subscription { Name = "Filme", Download = new DownloadSettings { UpgradeQuality = upgradeQuality } };
            _downloadHistoryRepositoryMock
                .Setup(x => x.ExistsByItemIdAndSubscriptionIdAsync("bond-colt", subscription.Id))
                .ReturnsAsync(true);
            var upgradeJob = new DownloadJob { ItemId = "bond-colt", Title = "Bond", ItemInfo = new VideoInfo { Title = "Bond" } };
            _qualityUpgradeServiceMock
                .Setup(x => x.BuildUpgradeJobsAsync(subscription, It.Is<IReadOnlyList<KnownDownload>>(l => l.Count == 1 && l[0].Item.Id == "bond-colt" && l[0].Path == null), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new[] { upgradeJob });

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Equal(expectedJobs, jobs.Count);
            if (expectedJobs == 1)
            {
                Assert.Same(upgradeJob, jobs[0]);
            }
        }

        [Theory]
        [InlineData(true, 0, 1)]
        [InlineData(false, 1, 0)]
        public async Task GetJobsForSubscriptionAsync_ShouldRecognizeARepublishedItem_ByTheFileThisSubscriptionWrote(bool inHistoryByPath, int expectedNewJobs, int expectedKnown)
        {
            // Arrange: new id and URL, so the history does not know the item - but its file is on disk.
            var path = Path.Combine(Path.GetTempPath(), $"republished_{Guid.NewGuid():N}.mkv");
            File.WriteAllText(path, "old");
            try
            {
                var item = new ResultItem { Id = "1348395", Title = "Bond", UrlVideo = "https://media.example/4/bond_3360k.mp4" };
                _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new ResultChannels
                    {
                        Results = new Collection<ResultItem> { item },
                        QueryInfo = new QueryInfo { TotalResults = 1 }
                    }.ToDto(new ApiQueryDto(), false));
                _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                    .Returns(new VideoInfo { Title = "Bond", Language = "deu" });
                _fileNameBuilderServiceMock
                    .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                    .Returns(new DownloadPaths { DirectoryPath = Path.GetTempPath(), MainFilePath = path, SubtitleFilePath = path + ".ttml" });
                var subscription = new Subscription { Name = "Film Englisch", Download = new DownloadSettings { UpgradeQuality = true } };
                _downloadHistoryRepositoryMock
                    .Setup(x => x.GetLatestByDownloadPathAsync(path, subscription.Id))
                    .ReturnsAsync(inHistoryByPath ? new DownloadHistoryEntry { DownloadPath = path, ItemId = "old-id" } : null);
                IReadOnlyList<KnownDownload>? known = null;
                _qualityUpgradeServiceMock
                    .Setup(x => x.BuildUpgradeJobsAsync(subscription, It.IsAny<IReadOnlyList<KnownDownload>>(), It.IsAny<CancellationToken>()))
                    .Callback<Subscription, IReadOnlyList<KnownDownload>, CancellationToken>((_, list, _) => known = list)
                    .ReturnsAsync(Array.Empty<DownloadJob>());

                // Act
                var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

                // Assert
                Assert.Equal(expectedNewJobs, jobs.Count);
                Assert.Equal(expectedKnown, known!.Count);
                if (expectedKnown == 1)
                {
                    Assert.Equal(path, known[0].Path);
                }
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldTellArteSeasonsApart_ByThePageUrl()
        {
            // Arrange: MediathekView titles every season's first episode "... - (1/8)"; only arte's
            // page URL says which season it is.
            const string Title = "Ashes to Ashes – Zurück in die 80er - (1/8)";
            var items = new Collection<ResultItem>();
            for (var season = 1; season <= 3; season++)
            {
                items.Add(new ResultItem
                {
                    Id = $"s{season}",
                    Title = Title,
                    Channel = "ARTE.DE",
                    UrlVideo = $"https://arte.example/s{season}e1.mp4",
                    UrlWebsite = $"https://www.arte.tv/de/videos/123331-0{season}-A/ashes-to-ashes-zurueck-in-die-80er-staffel-{season}-1-8/"
                });
            }

            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ResultChannels { Results = items, QueryInfo = new QueryInfo { TotalResults = 3 } }.ToDto(new ApiQueryDto(), false));
            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(() => new VideoInfo { Title = Title, Language = "deu" });
            var named = new List<VideoInfo>();
            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns((VideoInfo info, Subscription _, DownloadContext _, FileType? _) =>
                {
                    named.Add(info);
                    return new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = $"/tmp/S{info.SeasonNumber:D2}E{info.EpisodeNumber:D2} - {info.Title}.mkv", SubtitleFilePath = "/tmp/s.ttml" };
                });

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(new Subscription { Name = "Ashes to Ashes" }, false, CancellationToken.None);

            // Assert: three jobs, three different files.
            Assert.Equal(3, jobs.Count);
            Assert.Equal(
                new[] { "/tmp/S01E01 - Ashes to Ashes – Zurück in die 80er.mkv", "/tmp/S02E01 - Ashes to Ashes – Zurück in die 80er.mkv", "/tmp/S03E01 - Ashes to Ashes – Zurück in die 80er.mkv" },
                jobs.Select(j => j.DownloadItems.First().DestinationPath).OrderBy(p => p, StringComparer.Ordinal));
            Assert.All(named, i => Assert.True(i.IsShow));
        }

        [Fact]
        public void GetWantedSubtitleLanguages_ShouldCombineMainAndExtractedAudioLanguages()
        {
            // Arrange
            var job = new DownloadJob { ItemId = "1", Title = "a", ItemInfo = new VideoInfo { Title = "a" } };
            job.DownloadItems.Add(new DownloadItem { JobType = DownloadType.AudioExtraction, Language = "eng", DestinationPath = "a.eng.mka" });
            job.DownloadItems.Add(new DownloadItem { JobType = DownloadType.SubtitleDownload, Language = "fra", DestinationPath = "a.fra.vtt" });

            // Act
            var wanted = SubtitleJobBuilder.GetWantedSubtitleLanguages(new DownloadSettings(), job, "de");

            // Assert
            Assert.Equal(new[] { "deu", "eng" }, wanted.OrderBy(l => l, StringComparer.Ordinal));
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldEmbedSubtitleUrl_WhenSubtitleDownloadIsDisabled()
        {
            // Arrange
            var subscription = new Subscription { Name = "TestSub" };
            var item = new ResultItem
            {
                Id = "123",
                UrlVideo = "http://video.mp4",
                UrlSubtitle = "http://subs.vtt"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };
            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            var videoInfo = new VideoInfo { Title = "Test", Language = "deu" };
            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/v.mp4", SubtitleFilePath = "/tmp/s.ttml" });

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            var job = Assert.Single(jobs);
            Assert.DoesNotContain(job.DownloadItems, d => d.JobType == DownloadType.SubtitleDownload);
            Assert.Equal("http://subs.vtt", job.MediaMetadata?.SubtitleUrl);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldExcludeUnprobeableStream_AndUseNextQuality_WhenStrictResolution()
        {
            // Arrange
            var subscription = new Subscription
            {
                Name = "TestSub",
                Download = new DownloadSettings { StrictResolution = true, SkipVideoQualityProbing = false }
            };
            var item = new ResultItem
            {
                Id = "123",
                UrlVideoHd = "http://hd.mp4",
                UrlVideo = "http://sd.mp4",
                UrlVideoLow = "http://low.mp4"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            var videoInfo = new VideoInfo { Title = "Test", Language = "deu" };
            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/v.mp4" });

            // Probing: HD fails (invalid/unmeasurable), SD=720p, Low=480p
            _ffmpegServiceMock
                .Setup(x => x.GetMediaInfoAsync("http://hd.mp4", It.IsAny<CancellationToken>()))
                .ReturnsAsync((LocalMediaInfo?)null);
            _ffmpegServiceMock
                .Setup(x => x.GetMediaInfoAsync("http://sd.mp4", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new LocalMediaInfo { FilePath = "http://sd.mp4", Height = 720 });
            _ffmpegServiceMock
                .Setup(x => x.GetMediaInfoAsync("http://low.mp4", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new LocalMediaInfo { FilePath = "http://low.mp4", Height = 480 });

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            // The unprobeable HD stream is excluded by StrictResolution; the next best (SD) is used.
            Assert.Single(jobs);
            Assert.Equal("http://sd.mp4", jobs[0].DownloadItems.First().SourceUrl);
            _ffmpegServiceMock.Verify(x => x.GetMediaInfoAsync("http://low.mp4", It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldKeepHighestStream_ViaEstimate_WhenProbeFails_AndNotStrict()
        {
            // Arrange
            var subscription = new Subscription { Name = "TestSub" };
            var item = new ResultItem
            {
                Id = "123",
                UrlVideoHd = "http://hd.mp4",
                UrlVideo = "http://sd.mp4"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            var videoInfo = new VideoInfo { Title = "Test", Language = "deu" };
            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/v.mp4" });

            // Probing fails for every stream (resolution unknown)
            _ffmpegServiceMock
                .Setup(x => x.GetMediaInfoAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((LocalMediaInfo?)null);

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            // Without StrictResolution the quality index estimate keeps the highest stream first.
            Assert.Single(jobs);
            Assert.Equal("http://hd.mp4", jobs[0].DownloadItems.First().SourceUrl);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldRespectMaxHeight_WhenRangeConfigured()
        {
            // Arrange
            var subscription = new Subscription
            {
                Name = "TestSub",
                Download = new DownloadSettings { MaxHeight = 720, SkipVideoQualityProbing = false }
            };
            var item = new ResultItem
            {
                Id = "123",
                UrlVideoHd = "http://hd.mp4",
                UrlVideo = "http://sd.mp4",
                UrlVideoLow = "http://low.mp4"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            var videoInfo = new VideoInfo { Title = "Test", Language = "deu" };
            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/v.mp4" });

            // Proberesulte: HD=1080p (excluded), SD=720p (matches), Low=480p (matches, lower rank)
            _ffmpegServiceMock
                .Setup(x => x.GetMediaInfoAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns((string url, CancellationToken _) =>
                {
                    var height = url switch
                    {
                        "http://hd.mp4" => 1080,
                        "http://sd.mp4" => 720,
                        _ => 480
                    };
                    return Task.FromResult<LocalMediaInfo?>(new LocalMediaInfo { FilePath = url, Height = height });
                });

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Single(jobs);
            var job = jobs[0];
            Assert.Equal("http://sd.mp4", job.DownloadItems.First().SourceUrl);

            // The item still carries the other matching quality as an execution-time fallback, in
            // case the chosen "http://sd.mp4" has since expired by the time the queue gets to it
            // (see DownloadItem.FallbackSourceUrls).
            Assert.Contains("http://low.mp4", job.DownloadItems.First().FallbackSourceUrls!);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldSkip_WhenNoStreamMatchesRange()
        {
            // Arrange
            var subscription = new Subscription
            {
                Name = "TestSub",
                Download = new DownloadSettings { MaxHeight = 360, SkipVideoQualityProbing = false }
            };
            var item = new ResultItem
            {
                Id = "123",
                UrlVideoHd = "http://hd.mp4",
                UrlVideo = "http://sd.mp4"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            var videoInfo = new VideoInfo { Title = "Test", Language = "deu" };
            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/v.mp4" });

            _ffmpegServiceMock
                .Setup(x => x.GetMediaInfoAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns((string url, CancellationToken _) => Task.FromResult<LocalMediaInfo?>(new LocalMediaInfo { FilePath = url, Height = 720 }));

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Empty(jobs);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldSkip_WhenAllStreamsAreUnprobeable_AndStrictResolution()
        {
            // Arrange
            var subscription = new Subscription
            {
                Name = "TestSub",
                Download = new DownloadSettings { StrictResolution = true, SkipVideoQualityProbing = false }
            };
            var item = new ResultItem
            {
                Id = "123",
                UrlVideoHd = "http://hd.mp4",
                UrlVideo = "http://sd.mp4"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock.Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            var videoInfo = new VideoInfo { Title = "Test", Language = "deu" };
            _videoParserMock.Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/v.mp4" });

            // Fail all probes (URLs invalid or resolution unmeasurable)
            _ffmpegServiceMock
                .Setup(x => x.GetMediaInfoAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((LocalMediaInfo?)null);

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Empty(jobs); // Should not create a job
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldSkip_IfFoundInHistoryByUrl_AndItemIdChanged()
        {
            // Arrange
            // The API re-published the same video under a new item ID, but the video URL is identical.
            // The download history must still detect the duplicate by URL to avoid re-downloading.
            var subscription = new Subscription { Id = Guid.NewGuid(), Name = "TestSub" };
            var item = new ResultItem
            {
                Id = "new-id",
                Title = "TestTitle",
                UrlVideo = "http://test.com/video.mp4"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock
                .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            var videoInfo = new VideoInfo { Title = "TestTitle", Language = "deu" };
            _videoParserMock
                .Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mp4" });

            _downloadHistoryRepositoryMock
                .Setup(x => x.ExistsByItemIdAndSubscriptionIdAsync("new-id", subscription.Id))
                .ReturnsAsync(false);
            _downloadHistoryRepositoryMock
                .Setup(x => x.ExistsByAnyUrlAndSubscriptionIdAsync(It.IsAny<IEnumerable<string>>(), subscription.Id))
                .ReturnsAsync(true);

            var config = new PluginConfiguration();
            config.Subscriptions.Add(subscription);
            _configurationProviderMock.Setup(x => x.ConfigurationOrNull).Returns(config);
            _configurationProviderMock.Setup(x => x.Configuration).Returns(config);

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Empty(jobs);
        }

        [Fact]
        public async Task ProcessSubscriptionAsync_ShouldQueueJobsAndUpdateTimestamp()
        {
            // Arrange
            var subscription = new Subscription { Id = Guid.NewGuid(), Name = "TestSub" };
            var item = new ResultItem
            {
                Id = "123",
                Title = "TestTitle",
                UrlVideo = "http://test.com/video.mp4"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock
                .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            var videoInfo = new VideoInfo { Title = "TestTitle", Language = "deu" };
            _videoParserMock
                .Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mp4" });

            var config = new PluginConfiguration();
            config.Subscriptions.Add(subscription);
            _configurationProviderMock.Setup(x => x.ConfigurationOrNull).Returns(config);
            _configurationProviderMock.Setup(x => x.Configuration).Returns(config);

            // Act
            var count = await _processor.ProcessSubscriptionAsync(subscription, CancellationToken.None);

            // Assert
            Assert.Equal(1, count);
            _downloadQueueManagerMock.Verify(x => x.QueueJob(It.IsAny<DownloadJob>(), subscription.Id), Times.Once);
            Assert.NotEqual(default, subscription.LastDownloadedTimestamp);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldSkipItem_WhenRequiredAudioLanguageIsNotFound()
        {
            // Arrange: RequiredAudioLanguage is set to "eng", but neither secondary-audio detection
            // is enabled nor does the main (German) track itself match - so the item has no way to
            // end up with an English track and must be skipped entirely.
            var subscription = new Subscription
            {
                Name = "TestSub",
                Accessibility = new AccessibilitySettings { RequiredAudioLanguage = "eng" }
            };
            var item = new ResultItem
            {
                Id = "123",
                Title = "TestTitle",
                UrlVideo = "http://test.com/video.mp4"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock
                .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            var videoInfo = new VideoInfo { Title = "TestTitle", Language = "deu" };
            _videoParserMock
                .Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mp4" });

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Empty(jobs);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldKeepItem_WhenMainTrackAlreadyMatchesRequiredAudioLanguage()
        {
            // Arrange: MediathekView itself already returned this item as the English-language
            // track (e.g. a distinct OV search result), so the main track alone already satisfies
            // the filter without any secondary-audio detection.
            var subscription = new Subscription
            {
                Name = "TestSub",
                Accessibility = new AccessibilitySettings { RequiredAudioLanguage = "eng" }
            };
            var item = new ResultItem
            {
                Id = "123",
                Title = "TestTitle (Originalversion)",
                UrlVideo = "http://test.com/video.mp4"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock
                .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            var videoInfo = new VideoInfo { Title = "TestTitle", Language = "eng" };
            _videoParserMock
                .Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mp4" });

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Single(jobs);
        }

        [Fact]
        public async Task GetJobsForSubscriptionAsync_ShouldKeepItem_WhenRequiredAudioLanguageIsFoundViaWorkaroundDetection()
        {
            // Arrange: the main track is German, but our own URL-based secondary-audio detection
            // (SecondaryAudioUrlHelper) finds and resolves an English original-version track for it -
            // that alone must be enough to satisfy the filter, even though MediathekView's own search
            // index never surfaced the English track as a distinct result.
            var subscription = new Subscription
            {
                Name = "TestSub",
                Accessibility = new AccessibilitySettings { RequiredAudioLanguage = "eng" },
                Download = new DownloadSettings
                {
                    DetectUndetectedSecondaryAudio = true,
                }
            };
            var item = new ResultItem
            {
                Id = "123",
                Title = "TestTitle",
                UrlVideoHd = "http://test.com/video_sendeton_1080p.mp4",
                UrlWebsite = "https://www.ardmediathek.de/video/Y3JpZDovL2Rhc2Vyc3RlLmRlL2FiYzEyMw"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock
                .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            var videoInfo = new VideoInfo { Title = "TestTitle", Language = "deu" };
            _videoParserMock
                .Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mkv" });

            _originalVersionLanguageResolverMock
                .Setup(x => x.TryGetOriginalVersionLanguageAsync(item.UrlWebsite, It.IsAny<CancellationToken>()))
                .ReturnsAsync("eng");

            // Act
            var jobs = await _processor.GetJobsForSubscriptionAsync(subscription, false, CancellationToken.None);

            // Assert
            Assert.Single(jobs);
            Assert.Contains(jobs[0].DownloadItems, i => i.Language == "eng");
        }

        [Fact]
        public async Task TestSubscriptionAsync_ShouldExcludeItem_WhenRequiredAudioLanguageIsNotFound()
        {
            // Arrange: mirrors GetJobsForSubscriptionAsync_ShouldSkipItem_WhenRequiredAudioLanguageIsNotFound -
            // the dry-run preview must agree with what a real run would actually download.
            var subscription = new Subscription
            {
                Name = "TestSub",
                Accessibility = new AccessibilitySettings { RequiredAudioLanguage = "eng" }
            };
            var item = new ResultItem
            {
                Id = "123",
                Title = "TestTitle",
                UrlVideo = "http://test.com/video.mp4"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock
                .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            var videoInfo = new VideoInfo { Title = "TestTitle", Language = "deu" };
            _videoParserMock
                .Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mp4" });

            // Act
            var results = new List<ResultItemDto>();
            await foreach (var result in _processor.TestSubscriptionAsync(subscription, CancellationToken.None))
            {
                results.Add(result);
            }

            // Assert
            Assert.Empty(results);
        }

        [Fact]
        public async Task TestSubscriptionAsync_ShouldIncludeItem_WhenMainTrackAlreadyMatchesRequiredAudioLanguage()
        {
            // Arrange
            var subscription = new Subscription
            {
                Name = "TestSub",
                Accessibility = new AccessibilitySettings { RequiredAudioLanguage = "eng" }
            };
            var item = new ResultItem
            {
                Id = "123",
                Title = "TestTitle (Originalversion)",
                UrlVideo = "http://test.com/video.mp4"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock
                .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            var videoInfo = new VideoInfo { Title = "TestTitle", Language = "eng" };
            _videoParserMock
                .Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mp4" });

            // Act
            var results = new List<ResultItemDto>();
            await foreach (var result in _processor.TestSubscriptionAsync(subscription, CancellationToken.None))
            {
                results.Add(result);
            }

            // Assert
            Assert.Single(results);
        }

        [Fact]
        public async Task TestSubscriptionAsync_ShouldIncludeItem_WhenRequiredAudioLanguageIsFoundViaWorkaroundDetection()
        {
            // Arrange: mirrors GetJobsForSubscriptionAsync_ShouldKeepItem_WhenRequiredAudioLanguageIsFoundViaWorkaroundDetection -
            // the dry-run preview must find the same URL-derived secondary track a real run would.
            var subscription = new Subscription
            {
                Name = "TestSub",
                Accessibility = new AccessibilitySettings { RequiredAudioLanguage = "eng" },
                Download = new DownloadSettings
                {
                    DetectUndetectedSecondaryAudio = true,
                }
            };
            var item = new ResultItem
            {
                Id = "123",
                Title = "TestTitle",
                UrlVideoHd = "http://test.com/video_sendeton_1080p.mp4",
                UrlWebsite = "https://www.ardmediathek.de/video/Y3JpZDovL2Rhc2Vyc3RlLmRlL2FiYzEyMw"
            };

            var resultChannels = new ResultChannels
            {
                Results = new Collection<ResultItem> { item },
                QueryInfo = new QueryInfo { TotalResults = 1 }
            };

            _apiClientMock
                .Setup(x => x.SearchAsync(It.IsAny<ApiQueryDto>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(resultChannels.ToDto(new ApiQueryDto(), false));

            var videoInfo = new VideoInfo { Title = "TestTitle", Language = "deu" };
            _videoParserMock
                .Setup(x => x.ParseVideoInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(videoInfo);

            _fileNameBuilderServiceMock
                .Setup(x => x.GenerateDownloadPaths(It.IsAny<VideoInfo>(), It.IsAny<Subscription>(), It.IsAny<DownloadContext>(), It.IsAny<FileType?>()))
                .Returns(new DownloadPaths { DirectoryPath = "/tmp", MainFilePath = "/tmp/video.mkv" });

            _originalVersionLanguageResolverMock
                .Setup(x => x.TryGetOriginalVersionLanguageAsync(item.UrlWebsite, It.IsAny<CancellationToken>()))
                .ReturnsAsync("eng");

            // Act
            var results = new List<ResultItemDto>();
            await foreach (var result in _processor.TestSubscriptionAsync(subscription, CancellationToken.None))
            {
                results.Add(result);
            }

            // Assert
            Assert.Single(results);
        }
    }
}
