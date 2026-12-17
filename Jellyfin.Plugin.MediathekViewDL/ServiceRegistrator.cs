using System;
using System.IO;
using System.Net.Http;
using Jellyfin.Plugin.MediathekViewDL.Channels;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Providers;
using Jellyfin.Plugin.MediathekViewDL.Services;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Handlers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Queue;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Sync;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Controller.Subtitles;
using MediathekView.Api;
using MediathekView.Api.External;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Jellyfin.Plugin.MediathekViewDL
{
    /// <summary>
    /// Registers plugin services.
    /// </summary>
    public class ServiceRegistrator : IPluginServiceRegistrator
    {
        /// <inheritdoc />
        public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
        {
            // Register a named client for FileDownloader
            serviceCollection.AddHttpClient("FileDownloaderClient");

            // Register the typed client for API with live configuration. Named explicitly (rather than
            // the parameterless overload, which derives the HttpClientFactory registration name from
            // just the simple type name "IMediathekViewApiClient") so this doesn't collide with the
            // upstream plugin's identically-named-but-different-assembly interface when both are
            // installed side by side: AddHttpClient<TClient,...>() reserves that name for the TClient
            // *type*, and two distinct assemblies both owning a type called "IMediathekViewApiClient"
            // trips HttpClientFactory's "name already bound to a different type" check, throwing
            // during plugin service registration for whichever plugin registers second.
            serviceCollection.AddSingleton<IOptionsMonitor<MediathekViewApiClientOptions>, MediathekViewApiClientOptionsMonitor>();
            serviceCollection.AddHttpClient<IMediathekViewApiClient, MediathekViewApiClient>("MediathekViewDLFork.MediathekViewApiClient");

            // Register a typed client per broadcaster-specific original-version language resolver
            // (each needs its own HttpClient, not IHttpClientFactory), all discoverable together as
            // IBroadcasterOriginalVersionLanguageResolver so the composite below can dispatch by URL.
            // Explicitly named for the same cross-plugin collision reason as above.
            serviceCollection.AddHttpClient<IBroadcasterOriginalVersionLanguageResolver, ArdOriginalVersionLanguageResolver>("MediathekViewDLFork.ArdOriginalVersionLanguageResolver");
            serviceCollection.AddHttpClient<IBroadcasterOriginalVersionLanguageResolver, ArteOriginalVersionLanguageResolver>("MediathekViewDLFork.ArteOriginalVersionLanguageResolver");
            serviceCollection.AddTransient<IOriginalVersionLanguageResolver, OriginalVersionLanguageResolver>();

            // Reads HLS playlists before a download so a live stream is not recorded without end.
            serviceCollection.AddHttpClient<IHlsLiveStreamDetector, HlsLiveStreamDetector>("MediathekViewDLFork.HlsLiveStreamDetector");
            serviceCollection.AddHttpClient<IHlsSubtitleTrackReader, HlsSubtitleTrackReader>("MediathekViewDLFork.HlsSubtitleTrackReader");
            serviceCollection.AddHttpClient<IArdSubtitleTrackReader, ArdSubtitleTrackReader>("MediathekViewDLFork.ArdSubtitleTrackReader");
            serviceCollection.AddTransient<SubtitleJobBuilder>();

            // One store for the whole server: the resolver above is transient, and an answer is only
            // worth remembering if the next subscription run sees it.
            // Kept in a file, so a restart or plugin update does not ask the broadcasters again for
            // every original version of every subscription.
            serviceCollection.AddSingleton(_ => new OriginalVersionLanguageCache(
                TimeProvider.System,
                Path.Combine(Plugin.Instance!.DataFolderPath, "original-version-languages.json")));

            // Quality upgrades: the rejections are remembered across subscription runs.
            serviceCollection.AddSingleton(_ => new QualityUpgradeRejections(TimeProvider.System));
            serviceCollection.AddTransient<IQualityUpgradeService, QualityUpgradeService>();
            serviceCollection.AddTransient<ILanguageVersionFinder, LanguageVersionFinder>();

            // Database
            serviceCollection.AddDbContext<MediathekViewDlDbContext>(options =>
            {
                var dbPath = Path.Combine(Plugin.Instance!.DataFolderPath, "mediathek-dl.db");
                var dbDir = Path.GetDirectoryName(dbPath);
                if (!string.IsNullOrEmpty(dbDir) && !Directory.Exists(dbDir))
                {
                    Directory.CreateDirectory(dbDir);
                }

                options.UseSqlite($"Data Source={dbPath}");
            });

            serviceCollection.AddSingleton<DatabaseMigrator>();
            serviceCollection.AddHostedService<MigrationHostedService>();
            serviceCollection.AddSingleton<IDownloadHistoryRepository, DbDownloadHistoryRepository>();

            serviceCollection.AddSingleton<IConfigurationProvider, PluginConfigurationProvider>();
            serviceCollection.AddSingleton<IQueryParser, QueryParser>();
            serviceCollection.AddSingleton<ILanguageDetectionService, LanguageDetectionService>();
            serviceCollection.AddSingleton<IVideoParser, VideoParser>();
            serviceCollection.AddSingleton<IFileNameBuilderService, FileNameBuilderService>();
            serviceCollection.AddSingleton<ILocalMediaScanner, LocalMediaScanner>();
            serviceCollection.AddSingleton<IUndefinedAudioLanguageBackfill, UndefinedAudioLanguageBackfill>();
            // IMediathekViewApiClient is already registered via AddHttpClient above
            serviceCollection.AddTransient<IFFmpegService, FFmpegService>();
            serviceCollection.AddTransient<ILanguageVersionSync, LanguageVersionSync>();
            serviceCollection.AddTransient<IAudioTrackEmbedder, AudioTrackEmbedder>();
            serviceCollection.AddTransient<IAudioTrackSync, AudioTrackSync>();
            serviceCollection.AddTransient<IFileDownloader, FileDownloader>();
            serviceCollection.AddTransient<IVideoQualitySelector, VideoQualitySelector>();
            serviceCollection.AddTransient<ISubscriptionProcessor, SubscriptionProcessor>();

            // Live TV
            serviceCollection.AddSingleton<ITunerHost, LiveTv.ZappTunerHost>();
            serviceCollection.AddSingleton<IListingsProvider, LiveTv.ZappListingsProvider>();

            // Virtual channel (no download / STRMs; streams on demand)
            serviceCollection.AddSingleton<IChannel, MediathekChannel>();

            // Register Download Handlers
            serviceCollection.AddTransient<IDownloadHandler, FFmpegDownloadHandler>();
            serviceCollection.AddTransient<IDownloadHandler, SubtitleDownloadHandler>();
            serviceCollection.AddTransient<IDownloadHandler, AudioExtractionHandler>();
            serviceCollection.AddTransient<IDownloadHandler, AudioResyncHandler>();
            serviceCollection.AddTransient<IDownloadHandler, StreamingUrlHandler>();

            serviceCollection.AddTransient<IDownloadManager, DownloadManager>();

            // Reads HLS playlists before a download, so a live stream is not recorded without end.
            serviceCollection.AddHttpClient<IHlsLiveStreamDetector, HlsLiveStreamDetector>();
            serviceCollection.AddSingleton<IDownloadQueueManager, DownloadQueueManager>();
            serviceCollection.AddSingleton<IUrlValidationService, UrlValidationService>();
            serviceCollection.AddTransient<INfoService, NfoService>();

            // Broadcaster preview images ("-thumb.jpg") read from the item's Mediathek page.
            serviceCollection.AddHttpClient(ThumbnailService.HttpClientName);
            serviceCollection.AddTransient<IThumbnailService, ThumbnailService>();
            // Metadata providers (the providers themselves are discovered by Jellyfin)
            serviceCollection.AddTransient<IEmbeddedMetadataReader, EmbeddedMetadataReader>();
            serviceCollection.AddSingleton<IMediathekMetadataResolver, MediathekMetadataResolver>();

            // Subtitle provider: unlike metadata providers, Jellyfin resolves ISubtitleProvider via DI
            serviceCollection.AddSingleton<ISubtitleProvider, MediathekSubtitleProvider>();
        }
    }
}
