using System;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Metadata;

/// <summary>
/// Finds a TMDB episode by its broadcast date instead of by season/episode number, so a library
/// that counts seasons by calendar year (e.g. "Staffel 2025") still gets TMDB's descriptions and
/// images although TMDB numbers its seasons differently.
/// </summary>
public interface ITmdbEpisodeLookup
{
    /// <summary>
    /// Finds the episode of a series that aired on the given day.
    /// </summary>
    /// <param name="seriesId">The TMDB series id.</param>
    /// <param name="apiKey">The TMDB API key (v3) or read access token (v4).</param>
    /// <param name="airDate">The broadcast day (German local date).</param>
    /// <param name="title">The episode title from the Mediathek, used to choose between several episodes on one day.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The episode, or null when none or no unambiguous one aired that day.</returns>
    Task<TmdbEpisode?> FindEpisodeByAirDateAsync(int seriesId, string apiKey, DateOnly airDate, string title, CancellationToken cancellationToken);

    /// <summary>
    /// Downloads an episode still image to a file.
    /// </summary>
    /// <param name="stillPath">The still path as TMDB returns it, e.g. "/abc.jpg".</param>
    /// <param name="destinationPath">Where to store the image.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>True if the image was stored.</returns>
    Task<bool> DownloadStillAsync(string stillPath, string destinationPath, CancellationToken cancellationToken);
}
