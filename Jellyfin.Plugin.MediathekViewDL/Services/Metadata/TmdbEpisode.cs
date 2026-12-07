using System;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Metadata;

/// <summary>
/// One episode as TMDB lists it, reduced to what the plugin writes next to a download.
/// </summary>
/// <param name="SeasonNumber">TMDB's own (running) season number - never written to the NFO.</param>
/// <param name="EpisodeNumber">TMDB's own episode number within that season - never written to the NFO.</param>
/// <param name="Name">The episode title on TMDB.</param>
/// <param name="Overview">The episode description on TMDB; may be empty.</param>
/// <param name="StillPath">The path of the episode still image on TMDB's image server, e.g. "/abc.jpg"; may be empty.</param>
/// <param name="AirDate">The day TMDB says the episode first aired.</param>
public record TmdbEpisode(
    int SeasonNumber,
    int EpisodeNumber,
    string Name,
    string Overview,
    string StillPath,
    DateOnly AirDate);
