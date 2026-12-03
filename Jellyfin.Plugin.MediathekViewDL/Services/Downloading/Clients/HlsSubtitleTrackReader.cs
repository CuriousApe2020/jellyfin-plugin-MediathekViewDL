using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;

/// <summary>
/// Reads subtitle tracks from HLS master playlists.
/// </summary>
/// <remarks>
/// MediathekView passes on at most one subtitle file per item, and for arte none at all reached the
/// plugin, while arte's stream itself lists every track, e.g. for "Life on Mars" German for the hard
/// of hearing, French, Polish and forced English. Each track is a small playlist naming one complete
/// WebVTT file:
/// <code>
/// #EXT-X-MEDIA:TYPE=SUBTITLES,LANGUAGE="de",NAME="Deutsch (Für Gehörlose und Schwerhörige)",FORCED=NO,
///   CHARACTERISTICS="...,public.accessibility.describes-music-and-sound",URI=".../112349-001-A_st_VA-MAL.m3u8"
/// </code>
/// </remarks>
public partial class HlsSubtitleTrackReader : IHlsSubtitleTrackReader
{
    private const string PlaylistHeader = "#EXTM3U";
    private const string MediaTag = "#EXT-X-MEDIA:";
    private const string HearingImpairedCharacteristic = "public.accessibility.describes-music-and-sound";

    private static readonly TimeSpan _requestTimeout = TimeSpan.FromSeconds(20);

    private readonly HttpClient _httpClient;
    private readonly ILogger<HlsSubtitleTrackReader> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="HlsSubtitleTrackReader"/> class.
    /// </summary>
    /// <param name="httpClient">The HTTP client.</param>
    /// <param name="logger">The logger.</param>
    public HlsSubtitleTrackReader(HttpClient httpClient, ILogger<HlsSubtitleTrackReader> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<HlsSubtitleTrack>> GetSubtitleTracksAsync(string url, CancellationToken cancellationToken)
    {
        if (!HlsLiveStreamDetector.IsHlsUrl(url))
        {
            return Array.Empty<HlsSubtitleTrack>();
        }

        var masterUri = new Uri(url);
        var playlist = await TryReadPlaylistAsync(masterUri, cancellationToken).ConfigureAwait(false);
        return playlist is null ? Array.Empty<HlsSubtitleTrack>() : ParseSubtitleTracks(playlist, masterUri);
    }

    /// <inheritdoc />
    public async Task<string?> ResolveSubtitleFileUrlAsync(HlsSubtitleTrack track, CancellationToken cancellationToken)
    {
        var playlistUri = new Uri(track.PlaylistUrl);
        var playlist = await TryReadPlaylistAsync(playlistUri, cancellationToken).ConfigureAwait(false);
        if (playlist is null)
        {
            return null;
        }

        var segments = GetSegmentUris(playlist);
        if (segments.Count != 1)
        {
            _logger.LogDebug(
                "Subtitle track '{Name}' ({Url}) is split into {Count} segments; only tracks with one complete file are downloaded.",
                track.Name,
                track.PlaylistUrl,
                segments.Count);
            return null;
        }

        return Uri.TryCreate(playlistUri, segments[0], out var fileUri) ? fileUri.AbsoluteUri : null;
    }

    /// <summary>
    /// Lists the subtitle tracks of a master playlist.
    /// </summary>
    /// <param name="masterPlaylist">The master playlist's text.</param>
    /// <param name="masterUri">The master playlist's URI, to resolve relative track URIs against.</param>
    /// <returns>The tracks with a known language and a URI, in playlist order.</returns>
    internal static IReadOnlyList<HlsSubtitleTrack> ParseSubtitleTracks(string masterPlaylist, Uri masterUri)
    {
        var tracks = new List<HlsSubtitleTrack>();
        using var reader = new StringReader(masterPlaylist);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            line = line.Trim();
            if (!line.StartsWith(MediaTag, StringComparison.Ordinal))
            {
                continue;
            }

            var attributes = ParseAttributes(line[MediaTag.Length..]);
            if (!string.Equals(attributes.GetValueOrDefault("TYPE"), "SUBTITLES", StringComparison.Ordinal))
            {
                continue;
            }

            var language = LanguageCodes.Normalize(attributes.GetValueOrDefault("LANGUAGE"));
            var uri = attributes.GetValueOrDefault("URI");
            if (language is null || string.IsNullOrWhiteSpace(uri) || !Uri.TryCreate(masterUri, uri, out var trackUri))
            {
                continue;
            }

            var characteristics = attributes.GetValueOrDefault("CHARACTERISTICS") ?? string.Empty;
            tracks.Add(new HlsSubtitleTrack(
                language,
                attributes.GetValueOrDefault("NAME") ?? language,
                string.Equals(attributes.GetValueOrDefault("FORCED"), "YES", StringComparison.OrdinalIgnoreCase),
                characteristics.Split(',').Any(c => string.Equals(c.Trim(), HearingImpairedCharacteristic, StringComparison.Ordinal)),
                trackUri.AbsoluteUri));
        }

        return tracks;
    }

    private static Dictionary<string, string> ParseAttributes(string attributeList)
    {
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match match in AttributeRegex().Matches(attributeList))
        {
            attributes[match.Groups["key"].Value] = match.Groups["value"].Value.Trim('"');
        }

        return attributes;
    }

    private static List<string> GetSegmentUris(string mediaPlaylist)
    {
        var segments = new List<string>();
        using var reader = new StringReader(mediaPlaylist);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            line = line.Trim();
            if (line.Length > 0 && !line.StartsWith('#'))
            {
                segments.Add(line);
            }
        }

        return segments;
    }

    [GeneratedRegex("(?<key>[A-Z0-9-]+)=(?<value>\"[^\"]*\"|[^,]*)")]
    private static partial Regex AttributeRegex();

    private async Task<string?> TryReadPlaylistAsync(Uri uri, CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_requestTimeout);

            using var response = await _httpClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogDebug("HLS playlist '{Url}' answered {StatusCode}; no subtitle tracks read from it.", uri, response.StatusCode);
                return null;
            }

            var content = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            return content.TrimStart().StartsWith(PlaylistHeader, StringComparison.Ordinal) ? content : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not read HLS playlist '{Url}' for subtitle tracks.", uri);
            return null;
        }
    }
}
