using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FuzzySharp;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Providers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Handlers;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Sync;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using MediathekView.Api.Exceptions;
using MediathekView.Api.External;
using MediathekView.Api.Models;
using MediathekView.Api.Models.Enums;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;

/// <summary>
/// Looks up other language versions of the German videos a subscription downloaded: the programme
/// is identified like the metadata provider does it (the id in the download history, else the
/// metadata embedded in the file), then MediathekViewWeb is searched for the same programme in a
/// language the subscription keeps ("Eternal (Englisch)"). Each one found is queued as an audio
/// track; the download then compares it with the video and builds it in, synchronised, or keeps it
/// as a version of its own when it is cut differently.
/// </summary>
public class LanguageVersionFinder : ILanguageVersionFinder
{
    /// <summary>
    /// How many videos one subscription run looks up at most; the rest follow in the next runs.
    /// </summary>
    internal const int MaxLookupsPerRun = 25;

    /// <summary>
    /// How far the length of a language version may differ from the German one: synchronising copes
    /// with other cuts, but a much shorter or longer hit is another programme (a trailer, a report).
    /// </summary>
    internal const double MaxLengthRatioGap = 0.1;

    private const int MinTitleScore = 90;

    private readonly IDownloadHistoryRepository _historyRepository;
    private readonly IMediathekMetadataResolver _resolver;
    private readonly IMediathekViewApiClient _apiClient;
    private readonly IVideoParser _videoParser;
    private readonly IVideoQualitySelector _qualitySelector;
    private readonly QualityUpgradeRejections _rejections;
    private readonly ILogger<LanguageVersionFinder> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="LanguageVersionFinder"/> class.
    /// </summary>
    /// <param name="historyRepository">The download history.</param>
    /// <param name="resolver">Identifies the programme a file came from.</param>
    /// <param name="apiClient">The MediathekViewWeb client.</param>
    /// <param name="videoParser">Reads language and numbering from titles.</param>
    /// <param name="qualitySelector">Picks the address to download.</param>
    /// <param name="rejections">Remembers videos looked up recently.</param>
    /// <param name="logger">The logger.</param>
    public LanguageVersionFinder(
        IDownloadHistoryRepository historyRepository,
        IMediathekMetadataResolver resolver,
        IMediathekViewApiClient apiClient,
        IVideoParser videoParser,
        IVideoQualitySelector qualitySelector,
        QualityUpgradeRejections rejections,
        ILogger<LanguageVersionFinder> logger)
    {
        _historyRepository = historyRepository;
        _resolver = resolver;
        _apiClient = apiClient;
        _videoParser = videoParser;
        _qualitySelector = qualitySelector;
        _rejections = rejections;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DownloadJob>> FindAsync(Subscription subscription, IReadOnlyCollection<string> claimed, CancellationToken cancellationToken)
    {
        var jobs = new List<DownloadJob>();
        var selection = AudioLanguageSelection.From(subscription.Download);
        if (!subscription.Download.SearchLanguageVersions || subscription.IsVirtual || subscription.Download.UseStreamingUrlFiles || selection.IsEmptyFilter)
        {
            return jobs;
        }

        var history = await _historyRepository.GetBySubscriptionIdAsync(subscription.Id).ConfigureAwait(false) ?? [];
        var knownItems = history.Select(e => e.ItemId).ToHashSet(StringComparer.Ordinal);
        var embedded = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in history)
        {
            if (EmbeddedAudioTrack.TryParse(entry.DownloadPath, out var video, out var language))
            {
                embedded.Add(video + "|" + language);
            }
        }

        var lookups = 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in history.OrderByDescending(e => e.Id))
        {
            var path = entry.DownloadPath;
            var key = "langversions:" + path;
            if (lookups >= MaxLookupsPerRun
                || !IsGermanVideo(path)
                || !seen.Add(path)
                || claimed.Contains(path)
                || _rejections.IsRejected(key)
                || !File.Exists(path))
            {
                continue;
            }

            lookups++;

            // Looked up at most once a week - also when something was found: the job then records it.
            _rejections.Reject(key, QualityUpgradeRejections.MismatchLifetime);
            var job = await FindForVideoAsync(subscription, selection, path, knownItems, embedded, cancellationToken).ConfigureAwait(false);
            if (job is not null)
            {
                jobs.Add(job);
            }
        }

        return jobs;
    }

    /// <summary>
    /// Tells whether a search result is a language version of the German programme.
    /// </summary>
    /// <param name="german">The German programme, parsed.</param>
    /// <param name="germanLength">Its length, if known.</param>
    /// <param name="candidate">The search result, parsed.</param>
    /// <param name="candidateLength">The search result's length.</param>
    /// <returns>True for the same programme in another language.</returns>
    internal static bool IsLanguageVersionOf(VideoInfo german, TimeSpan? germanLength, VideoInfo candidate, TimeSpan candidateLength)
    {
        var language = LanguageCodes.Normalize(candidate.Language);
        if (language is null || language == "deu" || OriginalVersionLanguagePolicy.IsUndefined(language)
            || candidate.HasAudiodescription || candidate.HasClearLanguage || candidate.HasSignLanguage || candidate.IsTrailer)
        {
            return false;
        }

        if (germanLength is { } g && g > TimeSpan.Zero && candidateLength > TimeSpan.Zero
            && Math.Abs((candidateLength - g).TotalSeconds) > g.TotalSeconds * MaxLengthRatioGap)
        {
            return false;
        }

        if (german.HasSeasonEpisodeNumbering && candidate.HasSeasonEpisodeNumbering)
        {
            return german.SeasonNumber == candidate.SeasonNumber && german.EpisodeNumber == candidate.EpisodeNumber;
        }

        return !string.IsNullOrWhiteSpace(german.Title)
            && !string.IsNullOrWhiteSpace(candidate.Title)
            && Fuzz.TokenSortRatio(german.Title.ToLowerInvariant(), candidate.Title.ToLowerInvariant()) >= MinTitleScore;
    }

    private static bool IsGermanVideo(string path) =>
        string.Equals(Path.GetExtension(path), ".mkv", StringComparison.OrdinalIgnoreCase)
        && AudioExtractionHandler.VideoLanguageOf(path) == "deu"
        && !IsLanguageVersionFile(path);

    private static bool IsLanguageVersionFile(string path)
    {
        // "Film - Englisch.mkv": a language version kept as a video of its own, not a German video.
        var name = Path.GetFileNameWithoutExtension(path);
        var dash = name.LastIndexOf(" - ", StringComparison.Ordinal);
        return dash > 0 && EmbeddedAudioTrack.TryParseLanguageVersion(Path.Combine(Path.GetDirectoryName(path)!, name[..dash] + ".mkv"), path, out _, out _);
    }

    private async Task<DownloadJob?> FindForVideoAsync(
        Subscription subscription,
        AudioLanguageSelection selection,
        string videoPath,
        HashSet<string> knownItems,
        HashSet<string> embedded,
        CancellationToken cancellationToken)
    {
        // 1. Which programme the file is: the history id, else the metadata embedded in the file.
        var programme = await _resolver.ResolveItemAsync(new MediathekItemLookup { Path = videoPath, AllowSearch = false }, cancellationToken).ConfigureAwait(false);
        if (programme is null || string.IsNullOrWhiteSpace(programme.OriginalTitle))
        {
            _logger.LogDebug("Not looking for language versions of '{Video}': its programme is not known.", videoPath);
            return null;
        }

        var german = _videoParser.ParseVideoInfo(programme.Topic, programme.OriginalTitle, programme.Channel);
        if (german is null || string.IsNullOrWhiteSpace(german.Title))
        {
            return null;
        }

        // 2. The same programme in other languages: by topic and title, else by title alone (the
        //    language version is sometimes filed under another topic).
        var results = await SearchAsync(programme.Topic, german.Title, cancellationToken).ConfigureAwait(false);
        var candidates = Candidates(results, german, programme, selection);
        if (candidates.Count == 0 && !string.IsNullOrWhiteSpace(programme.Topic))
        {
            candidates = Candidates(await SearchAsync(null, german.Title, cancellationToken).ConfigureAwait(false), german, programme, selection);
        }

        // 3. Only what is not there yet: built in, kept as a version of its own, or a track file.
        var baseName = Path.ChangeExtension(videoPath, null);
        var job = new DownloadJob
        {
            ItemId = programme.Id ?? string.Empty,
            Title = $"Sprachfassung: {german.Title}",
            ItemInfo = new VideoInfo { Title = german.Title, Language = "deu" },
            IsLanguageVersionLookup = true,
        };
        foreach (var (language, candidate) in candidates)
        {
            if (knownItems.Contains(candidate.Id)
                || embedded.Contains(videoPath + "|" + language)
                || File.Exists(baseName + "." + language + ".mka")
                || File.Exists(EmbeddedAudioTrack.LanguageVersionPath(videoPath, language, false)))
            {
                continue;
            }

            var urls = await _qualitySelector.GetOrderedCandidatesAsync(candidate.VideoUrls, subscription.Download, cancellationToken).ConfigureAwait(false);
            if (urls.Count == 0)
            {
                continue;
            }

            job.DownloadItems.Add(new DownloadItem
            {
                SourceUrl = urls[0].Url,
                FallbackSourceUrls = urls.Skip(1).Select(u => u.Url).ToList(),
                DestinationPath = baseName + "." + language + ".mka",
                Language = language,
                CleanAudioTrackLabel = subscription.Download.CleanAudioTrackLabels,
                SourceItemId = candidate.Id,
                JobType = DownloadType.AudioExtraction
            });
            _logger.LogInformation("Found the '{Language}' version of '{Video}' in the Mediathek ('{Title}'); queued to build it in.", language, videoPath, candidate.Title);
        }

        return job.DownloadItems.Count > 0 ? job : null;
    }

    private List<(string Language, ResultItemDto Item)> Candidates(IEnumerable<ResultItemDto> results, VideoInfo german, MediathekItemMetadata programme, AudioLanguageSelection selection)
    {
        // Per language the version closest in length to the German one.
        return results
            .Where(r => !string.Equals(r.Id, programme.Id, StringComparison.Ordinal))
            .Select(r => (Item: r, Parsed: _videoParser.ParseVideoInfo(r.Topic, r.Title, r.Channel)))
            .Where(r => r.Parsed is not null && IsLanguageVersionOf(german, programme.Duration, r.Parsed, r.Item.Duration))
            .Select(r => (Language: LanguageCodes.Normalize(r.Parsed!.Language)!, r.Item))
            .Where(r => selection.Allows(r.Language))
            .GroupBy(r => r.Language, StringComparer.Ordinal)
            .Select(g => g.OrderBy(r => programme.Duration is { } d ? (r.Item.Duration - d).Duration() : TimeSpan.Zero).First())
            .ToList();
    }

    private async Task<IReadOnlyList<ResultItemDto>> SearchAsync(string? topic, string title, CancellationToken cancellationToken)
    {
        var queries = new Collection<QueryFieldsDto>();
        if (!string.IsNullOrWhiteSpace(topic))
        {
            queries.Add(new QueryFieldsDto { Fields = [QueryFieldType.Topic], Query = topic });
        }

        queries.Add(new QueryFieldsDto { Fields = [QueryFieldType.Title], Query = title });
        try
        {
            var result = await _apiClient.SearchAsync(new ApiQueryDto { Queries = queries, Size = 50, SortBy = SortBy.Timestamp, SortOrder = SortOrder.Desc }, cancellationToken).ConfigureAwait(false);
            return result.Results.ToList();
        }
        catch (MediathekException ex)
        {
            _logger.LogWarning(ex, "Could not search MediathekViewWeb for language versions of '{Title}'.", title);
            return [];
        }
    }
}
