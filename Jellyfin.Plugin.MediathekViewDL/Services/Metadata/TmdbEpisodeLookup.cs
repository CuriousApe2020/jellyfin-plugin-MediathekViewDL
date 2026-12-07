using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using FuzzySharp;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Metadata;

/// <summary>
/// Default implementation of <see cref="ITmdbEpisodeLookup"/>, talking to TMDB's v3 API.
/// </summary>
/// <remarks>
/// Registered as a singleton so the answers below are shared by all downloads of a run: a daily
/// show downloads many episodes of the same TMDB season in a row, and each would otherwise fetch
/// the same season again.
/// </remarks>
public class TmdbEpisodeLookup : ITmdbEpisodeLookup
{
    /// <summary>
    /// The name of the <see cref="HttpClient"/> this service asks the factory for.
    /// </summary>
    public const string HttpClientName = "MediathekViewDLFork.Tmdb";

    /// <summary>
    /// The lowest title similarity (0-100) that may decide between several episodes of one day.
    /// </summary>
    internal const int MinTitleScore = 60;

    /// <summary>
    /// How far the best title match must be ahead of the second best to count as unambiguous.
    /// </summary>
    internal const int MinTitleScoreLead = 10;

    private const string ApiBaseUrl = "https://api.themoviedb.org/3";
    private const string ImageBaseUrl = "https://image.tmdb.org/t/p/original";
    private const string Language = "de-DE";

    // The season list changes rarely; the episodes of the running season change daily (TMDB gets
    // each new episode some time after it aired), so they are only kept briefly.
    private static readonly TimeSpan _seriesLifetime = TimeSpan.FromHours(6);
    private static readonly TimeSpan _seasonLifetime = TimeSpan.FromHours(1);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<TmdbEpisodeLookup> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<string, (DateTimeOffset Expires, object Value)> _cache = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="TmdbEpisodeLookup"/> class.
    /// </summary>
    /// <param name="httpClientFactory">The HTTP client factory.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="timeProvider">The time provider for the cache.</param>
    public TmdbEpisodeLookup(IHttpClientFactory httpClientFactory, ILogger<TmdbEpisodeLookup> logger, TimeProvider timeProvider)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Reads a TMDB series id from what a user typed: the bare id ("12345") or a TMDB link
    /// ("https://www.themoviedb.org/tv/12345-bares-fur-rares").
    /// </summary>
    /// <param name="value">The configured value.</param>
    /// <returns>The series id, or null if none can be read.</returns>
    public static int? ParseSeriesId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim();
        var tvIndex = text.IndexOf("/tv/", StringComparison.OrdinalIgnoreCase);
        if (tvIndex >= 0)
        {
            text = text[(tvIndex + 4)..];
        }

        var digits = new string(text.TakeWhile(char.IsAsciiDigit).ToArray());
        return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;
    }

    /// <summary>
    /// Picks the episode out of those that aired on one day.
    /// </summary>
    /// <param name="sameDay">The episodes of that day.</param>
    /// <param name="title">The Mediathek title.</param>
    /// <returns>The single episode of that day, the one whose title clearly matches best, or null.</returns>
    internal static TmdbEpisode? ChooseEpisode(IReadOnlyList<TmdbEpisode> sameDay, string title)
    {
        if (sameDay.Count == 0)
        {
            return null;
        }

        if (sameDay.Count == 1)
        {
            return sameDay[0];
        }

        var scored = sameDay
            .Select(e => (Episode: e, Score: Fuzz.TokenSortRatio(title.ToLowerInvariant(), e.Name.ToLowerInvariant())))
            .OrderByDescending(s => s.Score)
            .ToList();

        var best = scored[0];
        var second = scored[1];
        return best.Score >= MinTitleScore && best.Score - second.Score >= MinTitleScoreLead ? best.Episode : null;
    }

    /// <inheritdoc />
    public async Task<TmdbEpisode?> FindEpisodeByAirDateAsync(int seriesId, string apiKey, DateOnly airDate, string title, CancellationToken cancellationToken)
    {
        var seasons = await GetSeasonsAsync(seriesId, apiKey, cancellationToken).ConfigureAwait(false);
        if (seasons is null)
        {
            return null;
        }

        // TMDB's season boundaries do not fall on New Year, so the date is looked for in the season
        // that started last before it and, to be safe, the one before that. Specials (season 0) are
        // only searched if no regular season has the date - they often span every year.
        var candidates = seasons
            .Where(s => s.SeasonNumber > 0 && s.AirDate.HasValue && s.AirDate.Value <= airDate)
            .OrderByDescending(s => s.AirDate)
            .Take(2)
            .Select(s => s.SeasonNumber)
            .ToList();
        if (seasons.Any(s => s.SeasonNumber == 0))
        {
            candidates.Add(0);
        }

        foreach (var seasonNumber in candidates)
        {
            var episodes = await GetSeasonEpisodesAsync(seriesId, seasonNumber, apiKey, cancellationToken).ConfigureAwait(false);
            if (episodes is null)
            {
                continue;
            }

            var sameDay = episodes.Where(e => e.AirDate == airDate).ToList();
            if (sameDay.Count == 0)
            {
                continue;
            }

            var chosen = ChooseEpisode(sameDay, title);
            if (chosen is null)
            {
                _logger.LogInformation(
                    "TMDB lists {Count} episodes of series {SeriesId} on {AirDate}, none of them clearly matching '{Title}' - leaving it alone.",
                    sameDay.Count,
                    seriesId,
                    airDate,
                    title);
            }

            return chosen;
        }

        _logger.LogInformation("TMDB lists no episode of series {SeriesId} on {AirDate} (yet).", seriesId, airDate);
        return null;
    }

    /// <inheritdoc />
    public async Task<bool> DownloadStillAsync(string stillPath, string destinationPath, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(stillPath))
        {
            return false;
        }

        var tempPath = destinationPath + ".part";
        try
        {
            var client = _httpClientFactory.CreateClient(HttpClientName);
            using var response = await client.GetAsync(ImageBaseUrl + stillPath, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Downloading TMDB image '{StillPath}' failed with status {Status}.", stillPath, response.StatusCode);
                return false;
            }

            var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (source.ConfigureAwait(false))
            {
                var target = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None);
                await using (target.ConfigureAwait(false))
                {
                    await source.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
                }
            }

            File.Move(tempPath, destinationPath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not store TMDB image '{StillPath}' at '{Path}'.", stillPath, destinationPath);
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }

            return false;
        }
    }

    private async Task<IReadOnlyList<SeasonInfo>?> GetSeasonsAsync(int seriesId, string apiKey, CancellationToken cancellationToken)
    {
        var key = string.Create(CultureInfo.InvariantCulture, $"series:{seriesId}");
        if (TryGetCached(key, out IReadOnlyList<SeasonInfo>? cached))
        {
            return cached;
        }

        var series = await GetJsonAsync<SeriesResponse>(string.Create(CultureInfo.InvariantCulture, $"/tv/{seriesId}"), apiKey, cancellationToken).ConfigureAwait(false);
        if (series is null)
        {
            return null;
        }

        var seasons = series.Seasons
            .Select(s => new SeasonInfo(s.SeasonNumber, ParseDate(s.AirDate)))
            .ToList();
        _cache[key] = (_timeProvider.GetUtcNow() + _seriesLifetime, seasons);
        return seasons;
    }

    private async Task<IReadOnlyList<TmdbEpisode>?> GetSeasonEpisodesAsync(int seriesId, int seasonNumber, string apiKey, CancellationToken cancellationToken)
    {
        var key = string.Create(CultureInfo.InvariantCulture, $"season:{seriesId}:{seasonNumber}");
        if (TryGetCached(key, out IReadOnlyList<TmdbEpisode>? cached))
        {
            return cached;
        }

        var season = await GetJsonAsync<SeasonResponse>(string.Create(CultureInfo.InvariantCulture, $"/tv/{seriesId}/season/{seasonNumber}"), apiKey, cancellationToken).ConfigureAwait(false);
        if (season is null)
        {
            return null;
        }

        var episodes = new List<TmdbEpisode>();
        foreach (var e in season.Episodes)
        {
            if (ParseDate(e.AirDate) is DateOnly date)
            {
                episodes.Add(new TmdbEpisode(seasonNumber, e.EpisodeNumber, e.Name ?? string.Empty, e.Overview ?? string.Empty, e.StillPath ?? string.Empty, date));
            }
        }

        _cache[key] = (_timeProvider.GetUtcNow() + _seasonLifetime, episodes);
        return episodes;
    }

    private bool TryGetCached<T>(string key, out T? value)
        where T : class
    {
        if (_cache.TryGetValue(key, out var entry) && entry.Expires > _timeProvider.GetUtcNow() && entry.Value is T typed)
        {
            value = typed;
            return true;
        }

        value = null;
        return false;
    }

    private async Task<T?> GetJsonAsync<T>(string path, string apiKey, CancellationToken cancellationToken)
        where T : class
    {
        // A v4 "read access token" is a JWT and goes into the header; a v3 "API key" into the query.
        var isAccessToken = apiKey.StartsWith("eyJ", StringComparison.Ordinal) && apiKey.Contains('.', StringComparison.Ordinal);
        var url = $"{ApiBaseUrl}{path}?language={Language}";
        if (!isAccessToken)
        {
            url += "&api_key=" + Uri.EscapeDataString(apiKey);
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (isAccessToken)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        try
        {
            var client = _httpClientFactory.CreateClient(HttpClientName);
            using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                _logger.LogWarning("TMDB rejected the API key (401). Please check it in the plugin settings.");
                return null;
            }

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("TMDB request '{Path}' failed with status {Status}.", path, response.StatusCode);
                return null;
            }

            var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                return await JsonSerializer.DeserializeAsync<T>(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            _logger.LogWarning(ex, "TMDB request '{Path}' failed.", path);
            return null;
        }
    }

    private static DateOnly? ParseDate(string? value)
    {
        return DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
    }

    private sealed record SeasonInfo(int SeasonNumber, DateOnly? AirDate);

    private sealed record SeriesResponse
    {
        [JsonPropertyName("seasons")]
        public List<SeriesSeason> Seasons { get; init; } = new();
    }

    private sealed record SeriesSeason
    {
        [JsonPropertyName("season_number")]
        public int SeasonNumber { get; init; }

        [JsonPropertyName("air_date")]
        public string? AirDate { get; init; }
    }

    private sealed record SeasonResponse
    {
        [JsonPropertyName("episodes")]
        public List<SeasonEpisode> Episodes { get; init; } = new();
    }

    private sealed record SeasonEpisode
    {
        [JsonPropertyName("episode_number")]
        public int EpisodeNumber { get; init; }

        [JsonPropertyName("name")]
        public string? Name { get; init; }

        [JsonPropertyName("overview")]
        public string? Overview { get; init; }

        [JsonPropertyName("still_path")]
        public string? StillPath { get; init; }

        [JsonPropertyName("air_date")]
        public string? AirDate { get; init; }
    }
}
