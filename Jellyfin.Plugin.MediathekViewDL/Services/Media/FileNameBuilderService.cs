using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// Service for handling file name building operations.
/// </summary>
public class FileNameBuilderService : IFileNameBuilderService
{
    private readonly ILogger<FileNameBuilderService> _logger;
    private readonly IConfigurationProvider _configurationProvider;
    private readonly ILibraryManager _libraryManager;

    // Invalid characters for file names on most file systems
    private readonly char[] _invalidFileNameChars = Path.GetInvalidFileNameChars().Concat(new char[] { '<', '>', ':', '"', '/', '\\', '|', '?', '*' }).ToArray();

    // Only what the server's own file system forbids, plus "\\" (a path separator for every Windows
    // client) and control characters - for subscriptions that keep the title's real characters.
    private static readonly char[] _systemInvalidFileNameChars = Path.GetInvalidFileNameChars()
        .Concat(new[] { '/', '\\' })
        .Concat(Enumerable.Range(0, 32).Select(c => (char)c))
        .Distinct()
        .ToArray();

    private readonly char[] _invalidFolderNameChars = Path.GetInvalidPathChars().Concat(new char[] { '<', '>', ':', '"', '/', '\\', '|', '?', '*' }).ToArray();

    /// <summary>
    /// Initializes a new instance of the <see cref="FileNameBuilderService"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="configurationProvider">The configuration provider.</param>
    /// <param name="libraryManager">The library manager.</param>
    public FileNameBuilderService(
        ILogger<FileNameBuilderService> logger,
        IConfigurationProvider configurationProvider,
        ILibraryManager libraryManager)
    {
        _logger = logger;
        _configurationProvider = configurationProvider;
        _libraryManager = libraryManager;
    }

    /// <inheritdoc />
    public DownloadPaths GenerateDownloadPaths(VideoInfo videoInfo, Subscription subscription, DownloadContext context, FileType? forceType = null)
    {
        var paths = new DownloadPaths();

        string targetDirectory = BuildDirectoryName(videoInfo, subscription, context);
        if (string.IsNullOrWhiteSpace(targetDirectory))
        {
            return paths;
        }

        paths.MainType = forceType ?? GetTargetMainType(videoInfo, subscription);

        paths.DirectoryPath = targetDirectory;
        var mainFile = BuildFileName(videoInfo, subscription, paths.MainType);
        paths.MainFilePath = Path.Combine(paths.DirectoryPath, mainFile);
        paths.SubtitleFilePath = Path.Combine(targetDirectory, BuildFileName(videoInfo, subscription, FileType.Subtitle));
        paths.NfoFilePath = Path.ChangeExtension(paths.MainFilePath, ".nfo");

        return paths;
    }

    /// <inheritdoc />
    public string SanitizeFileName(string fileName)
    {
        return SanitizeFileName(fileName, _invalidFileNameChars);
    }

    private static string SanitizeFileName(string fileName, char[] invalidChars)
    {
        var sanitized = string.Join("_", fileName.Split(invalidChars));

        // "." and ".." are valid characters but name the current and the parent directory: combined
        // with a download path they would leave it.
        return sanitized.Trim('.', ' ').Length == 0 ? "_" : sanitized;
    }

    /// <inheritdoc />
    public string SanitizeDirectoryName(string directoryName)
    {
        return string.Join("_", directoryName.Split(_invalidFolderNameChars));
    }

    /// <inheritdoc />
    public string GetSubscriptionBaseDirectory(Subscription subscription, DownloadContext context)
    {
        return GetSubscriptionBaseDirectories(subscription, context).FirstOrDefault() ?? string.Empty;
    }

    /// <inheritdoc />
    public IEnumerable<string> GetSubscriptionBaseDirectories(Subscription subscription, DownloadContext context)
    {
        var config = _configurationProvider.ConfigurationOrNull;
        if (config == null)
        {
            return Enumerable.Empty<string>();
        }

        var results = new List<string>();

        if (!string.IsNullOrWhiteSpace(subscription.Download.DownloadPath))
        {
            results.Add(subscription.Download.DownloadPath);
            return results;
        }

        string subscriptionPath = SanitizeDirectoryName(subscription.Name);

        // Path for Shows
        string showDefault = GetDefaultPathForContext(config, context, true);
        if (!string.IsNullOrWhiteSpace(showDefault))
        {
            results.Add(Path.Combine(showDefault, subscriptionPath));
        }

        // Path for Movies
        string movieDefault = GetDefaultPathForContext(config, context, false);
        if (!string.IsNullOrWhiteSpace(movieDefault))
        {
            if (config.Paths.UseTopicForMoviePath || subscription.Download.AlwaysCreateSubfolder)
            {
                results.Add(Path.Combine(movieDefault, subscriptionPath));
            }
            else
            {
                results.Add(movieDefault);
            }
        }

        return results.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Builds a sanitized file name for the given video info and subscription.
    /// </summary>
    /// <param name="videoInfo">The video information.</param>
    /// <param name="subscription">The subscription settings.</param>
    /// <param name="targetType">The FileType we want.</param>
    /// <returns>The sanitized file name.</returns>
    private string BuildFileName(VideoInfo videoInfo, Subscription subscription, FileType targetType)
    {
        string fileNamePart = videoInfo switch
        {
            _ when subscription.Metadata.KeepOriginalTitle => string.Empty,
            { IsShow: true, HasSeasonEpisodeNumbering: true } when subscription.Metadata.ThreeDigitEpisodeNumbers => $"S{videoInfo.SeasonNumber!.Value:D2}E{videoInfo.EpisodeNumber!.Value:D3}",
            { IsShow: true, HasSeasonEpisodeNumbering: true } => $"S{videoInfo.SeasonNumber!.Value:D2}E{videoInfo.EpisodeNumber!.Value:D2}",
            { IsShow: true, HasAbsoluteNumbering: true } => $"{videoInfo.AbsoluteEpisodeNumber!.Value:D3}",
            _ => string.Empty
        };

        // The suffix belongs to the file name only; the NFO keeps the bare title.
        var title = videoInfo.Title + (subscription.Metadata.FileNameSuffix ?? string.Empty).TrimEnd();
        fileNamePart = string.IsNullOrWhiteSpace(fileNamePart) ? title : $"{fileNamePart} - {title}";

        if (targetType != FileType.Subtitle)
        {
            if (videoInfo.HasAudiodescription)
            {
                fileNamePart += " [AD]";
            }

            if (videoInfo.HasSignLanguage)
            {
                fileNamePart += " [DGS]";
            }
        }

        // Normalize before both the comparison and the suffix: a language that reached us as "de"
        // is German just as much as "deu" is, and comparing the raw string would append a
        // pointless ".de" to a German video and write a suffix the scan side then has to guess at.
        // Anything that names no language (an original version nobody could resolve) keeps the
        // explicit "und" marker, which is what the backfill later looks for.
        var languageSuffix = LanguageCodes.Normalize(videoInfo.Language) ?? LanguageCodes.Undetermined;
        if (languageSuffix != "deu" || targetType != FileType.Video)
        {
            fileNamePart += $".{languageSuffix}";
        }

        switch (targetType)
        {
            case FileType.Subtitle:
                fileNamePart += ".ttml";
                break;
            case FileType.Strm:
                fileNamePart += ".strm";
                break;
            case FileType.Video:
                fileNamePart += ".mkv";
                break;
            case FileType.Audio:
                fileNamePart += ".mka";
                break;
            default:
                _logger.LogError("Unknown file type '{TargetType}' for File '{FileName}'.", targetType, videoInfo.Title);
                break;
        }

        // Keeping the title's real characters, "/" (which would name a directory) becomes "-": it
        // joins two things far more often than anything else ("1/2", "Gold/Silber").
        return subscription.Metadata.KeepSpecialCharacters
            ? SanitizeFileName(fileNamePart.Replace('/', '-'), _systemInvalidFileNameChars)
            : SanitizeFileName(fileNamePart, _invalidFileNameChars);
    }

    /// <summary>
    /// Builds the target directory name based on video info and subscription settings.
    /// </summary>
    /// <param name="videoInfo">The video information.</param>
    /// <param name="subscription">The subscription settings.</param>
    /// <param name="context">The download context.</param>
    /// <returns>The target directory name. Returns an empty string if no valid path is configured.</returns>
    private string BuildDirectoryName(VideoInfo videoInfo, Subscription subscription, DownloadContext context)
    {
        var config = _configurationProvider.ConfigurationOrNull;

        if (config == null)
        {
            _logger.LogWarning("Plugin configuration not avilable. Cant build config paths.");
            return string.Empty;
        }

        string targetPath;
        if (string.IsNullOrWhiteSpace(subscription.Download.DownloadPath))
        {
            bool useShowDir = videoInfo.IsShow || subscription.Series.TreatNonEpisodesAsExtras;
            string defaultPath = GetDefaultPathForContext(config, context, useShowDir);
            string subscriptionPath = SanitizeDirectoryName(subscription.Name);
            if (string.IsNullOrWhiteSpace(defaultPath))
            {
                _logger.LogError("No default download path configured for {Context} {Type}. Cannot build directory name for subscription '{SubscriptionName}' and item '{Title}'.", context, videoInfo.IsShow ? "Show" : "Movie", subscription.Name, videoInfo.Title);
                return string.Empty;
            }

            if (useShowDir || config.Paths.UseTopicForMoviePath || subscription.Download.AlwaysCreateSubfolder)
            {
                targetPath = Path.Combine(defaultPath, subscriptionPath);
            }
            else
            {
                targetPath = defaultPath;
            }
        }
        else
        {
            targetPath = subscription.Download.DownloadPath;
        }

        if (string.IsNullOrWhiteSpace(targetPath))
        {
            _logger.LogError("No download path configured for subscription '{SubscriptionName}' or globally. Skipping item '{Title}'.", subscription.Name, videoInfo.Title);
            return string.Empty;
        }

        if (!subscription.Metadata.KeepOriginalTitle && ((videoInfo.IsShow && videoInfo.HasSeasonEpisodeNumbering) || (subscription.Series.TreatNonEpisodesAsExtras && videoInfo.SeasonNumber.HasValue)))
        {
            targetPath = Path.Combine(targetPath, $"Staffel {videoInfo.SeasonNumber!.Value}");
        }

        if (subscription.Series.TreatNonEpisodesAsExtras && !videoInfo.IsShow)
        {
            if (videoInfo.IsTrailer)
            {
                targetPath = Path.Combine(targetPath, "trailers");
            }
            else if (videoInfo.IsInterview)
            {
                targetPath = Path.Combine(targetPath, "interviews");
            }
            else
            {
                targetPath = Path.Combine(targetPath, "extras");
            }
        }

        if (!subscription.Series.TreatNonEpisodesAsExtras && !videoInfo.IsShow)
        {
            var sanitizedTitle = SanitizeDirectoryName(videoInfo.Title);
            targetPath = Path.Combine(targetPath, sanitizedTitle);
        }

        return targetPath;
    }

    private string GetDefaultPathForContext(PluginConfiguration? config, DownloadContext context, bool isShow)
    {
        if (config == null)
        {
            return string.Empty;
        }

        string path = context switch
        {
            DownloadContext.Manual => isShow ? config.Paths.DefaultManualShowPath : config.Paths.DefaultManualMoviePath,
            DownloadContext.Subscription => isShow ? config.Paths.DefaultSubscriptionShowPath : config.Paths.DefaultSubscriptionMoviePath,
            _ => string.Empty
        };

        if (string.IsNullOrWhiteSpace(path))
        {
            path = config.Paths.DefaultDownloadPath;
        }

        return path;
    }

    private FileType GetTargetMainType(VideoInfo videoInfo, Subscription subscription)
    {
        bool useStrm = subscription.Download.UseStreamingUrlFiles || (subscription.Series.SaveExtrasAsStrm && subscription.Series.TreatNonEpisodesAsExtras && !videoInfo.IsShow);
        if (useStrm)
        {
            return FileType.Strm;
        }

        // Audiodesc. should alwas be Audioonly, SignLang must be Video because else its nonsense
        //
        // The German check goes through the normalizer for the same reason the suffix does: a
        // language that reached us as "de" names German, and comparing the raw string would drop
        // the video to a sidecar audio track instead of writing the full episode.
        var isGerman = LanguageCodes.Normalize(videoInfo.Language) == "deu";
        if ((isGerman && !videoInfo.HasAudiodescription) || videoInfo.HasSignLanguage || subscription.Download.DownloadFullVideoForSecondaryAudio)
        {
            return FileType.Video;
        }

        return FileType.Audio;
    }

    /// <inheritdoc />
    public bool IsPathSafe(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var config = _configurationProvider.ConfigurationOrNull;
        if (config == null)
        {
            return false;
        }

        try
        {
            var normalizedPath = Path.GetFullPath(path);
            var normalizedPathWithSeparator = normalizedPath.EndsWith(Path.DirectorySeparatorChar)
                ? normalizedPath
                : normalizedPath + Path.DirectorySeparatorChar;

            var allowedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Add paths from configuration
            void AddIfNotNull(string? p)
            {
                if (!string.IsNullOrWhiteSpace(p))
                {
                    try
                    {
                        var fullPath = Path.GetFullPath(p);
                        if (!fullPath.EndsWith(Path.DirectorySeparatorChar))
                        {
                            fullPath += Path.DirectorySeparatorChar;
                        }

                        allowedPaths.Add(fullPath);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Error adding config path {Path} to allowed paths.", p);
                    }
                }
            }

            AddIfNotNull(config.Paths.DefaultDownloadPath);
            AddIfNotNull(config.Paths.DefaultSubscriptionShowPath);
            AddIfNotNull(config.Paths.DefaultSubscriptionMoviePath);
            AddIfNotNull(config.Paths.DefaultManualShowPath);
            AddIfNotNull(config.Paths.DefaultManualMoviePath);
            AddIfNotNull(config.Paths.TempDownloadPath);

            foreach (var sub in config.Subscriptions)
            {
                AddIfNotNull(sub.Download.DownloadPath);
            }

            // Add paths from Jellyfin libraries
            var virtualFolders = _libraryManager.GetVirtualFolders(false);
            if (virtualFolders != null)
            {
                foreach (var folder in virtualFolders)
                {
                    if (folder?.Locations != null && folder.CollectionType != CollectionTypeOptions.boxsets)
                    {
                        foreach (var folderPath in folder.Locations)
                        {
                            AddIfNotNull(folderPath);
                        }
                    }
                }
            }

            return allowedPaths.Any(allowed => normalizedPathWithSeparator.StartsWith(allowed, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error validating path safety for: {Path}", path);
            return false;
        }
    }
}
