using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Metadata;

/// <summary>
/// Completes an episode's NFO data from TMDB, matched by broadcast date: the description only
/// where the Mediathek has none, and an episode image ("-thumb.jpg") next to the video.
/// </summary>
/// <remarks>
/// The season and episode numbers in the NFO are never touched - the library keeps its own
/// counting (e.g. calendar year = season), whatever TMDB calls the episode.
/// </remarks>
public class EpisodeMetadataEnricher : IEpisodeMetadataEnricher
{
    private static readonly TimeZoneInfo _germanTime = FindGermanTimeZone();

    private readonly ITmdbEpisodeLookup _tmdb;
    private readonly IConfigurationProvider _configurationProvider;
    private readonly ILogger<EpisodeMetadataEnricher> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="EpisodeMetadataEnricher"/> class.
    /// </summary>
    /// <param name="tmdb">The TMDB lookup.</param>
    /// <param name="configurationProvider">The configuration provider (for the API key).</param>
    /// <param name="logger">The logger.</param>
    public EpisodeMetadataEnricher(ITmdbEpisodeLookup tmdb, IConfigurationProvider configurationProvider, ILogger<EpisodeMetadataEnricher> logger)
    {
        _tmdb = tmdb;
        _configurationProvider = configurationProvider;
        _logger = logger;
    }

    /// <summary>
    /// Gets the path of the episode image Jellyfin picks up for a video: "&lt;video name&gt;-thumb.jpg".
    /// </summary>
    /// <param name="nfoPath">The path of the episode's NFO (same name as the video).</param>
    /// <returns>The image path.</returns>
    public static string GetThumbPath(string nfoPath)
    {
        return Path.ChangeExtension(nfoPath, null) + "-thumb.jpg";
    }

    /// <summary>
    /// Converts the stored broadcast time (UTC) to the German calendar day TMDB lists it under.
    /// </summary>
    /// <param name="airDate">The broadcast time.</param>
    /// <returns>The broadcast day in German local time.</returns>
    public static DateOnly ToGermanDate(DateTime airDate)
    {
        var utc = airDate.Kind == DateTimeKind.Local ? airDate.ToUniversalTime() : DateTime.SpecifyKind(airDate, DateTimeKind.Utc);
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, _germanTime));
    }

    /// <inheritdoc />
    public async Task EnrichAsync(NfoDTO nfo, CancellationToken cancellationToken)
    {
        var seriesId = TmdbEpisodeLookup.ParseSeriesId(nfo.TmdbSeriesId);
        if (seriesId is null || !nfo.IsEpisode || nfo.AirDate is null)
        {
            return;
        }

        var apiKey = _configurationProvider.ConfigurationOrNull?.Network.TmdbApiKey;
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            _logger.LogWarning("A TMDB series id is set for '{Show}', but no TMDB API key is configured - skipping TMDB.", nfo.Show);
            return;
        }

        try
        {
            var airDate = ToGermanDate(nfo.AirDate.Value);
            var episode = await _tmdb.FindEpisodeByAirDateAsync(seriesId.Value, apiKey.Trim(), airDate, nfo.Title, cancellationToken).ConfigureAwait(false);
            if (episode is null)
            {
                return;
            }

            _logger.LogInformation(
                "Matched '{Title}' ({AirDate}) to TMDB episode S{Season}E{Episode} '{Name}'.",
                nfo.Title,
                airDate,
                episode.SeasonNumber,
                episode.EpisodeNumber,
                episode.Name);

            // The Mediathek's own description comes first; TMDB only fills a gap.
            if (string.IsNullOrWhiteSpace(nfo.Description) && !string.IsNullOrWhiteSpace(episode.Overview))
            {
                nfo.Description = episode.Overview;
            }

            var thumbPath = GetThumbPath(nfo.FilePath);
            if (!string.IsNullOrWhiteSpace(episode.StillPath) && !File.Exists(thumbPath))
            {
                await _tmdb.DownloadStillAsync(episode.StillPath, thumbPath, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Extra metadata must never cost the download itself.
            _logger.LogWarning(ex, "TMDB enrichment for '{Title}' failed.", nfo.Title);
        }
    }

    private static TimeZoneInfo FindGermanTimeZone()
    {
        foreach (var id in new[] { "Europe/Berlin", "W. Europe Standard Time" })
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
            {
                // try the next name
            }
        }

        return TimeZoneInfo.Utc;
    }
}
