using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;

/// <summary>
/// Reads subtitle tracks from ARD's page-gateway.
/// </summary>
/// <remarks>
/// MediathekView passes on only the first subtitle entry of an ARD item and drops its kind, so a
/// "forced" track (only the foreign-language parts) arrived looking like full subtitles. The
/// page-gateway lists every entry:
/// <code>
/// "subtitles": [{ "kind": "closed-captions", "languageCode": "deu", "sources": [{ "url": ".../webvtt/urn:ard:subtitle:..." }] }]
/// </code>
/// Kinds seen: "normal", "closed-captions" (with sounds and music) and "forced".
/// </remarks>
public class ArdSubtitleTrackReader : IArdSubtitleTrackReader
{
    private static readonly TimeSpan _requestTimeout = TimeSpan.FromSeconds(20);

    private readonly HttpClient _httpClient;
    private readonly ILogger<ArdSubtitleTrackReader> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ArdSubtitleTrackReader"/> class.
    /// </summary>
    /// <param name="httpClient">The HTTP client.</param>
    /// <param name="logger">The logger.</param>
    public ArdSubtitleTrackReader(HttpClient httpClient, ILogger<ArdSubtitleTrackReader> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    /// <summary>
    /// Checks whether a subtitle URL serves WebVTT (ARD: <c>/webvtt/</c> in the path, others: <c>.vtt</c>).
    /// </summary>
    /// <param name="url">The subtitle URL.</param>
    /// <returns>True for WebVTT.</returns>
    public static bool IsWebVtt(string url) =>
        url.Contains("/webvtt/", StringComparison.OrdinalIgnoreCase)
        || url.Split('?')[0].EndsWith(".vtt", StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    public async Task<IReadOnlyList<ArdSubtitleTrack>> GetSubtitleTracksAsync(string? itemWebsiteUrl, CancellationToken cancellationToken)
    {
        var itemId = GetItemId(itemWebsiteUrl);
        if (itemId is null)
        {
            return Array.Empty<ArdSubtitleTrack>();
        }

        // Same request the original-version language lookup uses; "mcV6=true" makes the
        // page-gateway include the media collection, which is where the subtitles are listed.
        var apiUrl = $"https://api.ardmediathek.de/page-gateway/pages/ard/item/{itemId}?devicetype=pc&embedded=false&mcV6=true";
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_requestTimeout);

            using var response = await _httpClient.GetAsync(apiUrl, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogDebug("ARD page-gateway answered {StatusCode} for '{Url}'; no subtitle tracks read.", response.StatusCode, itemWebsiteUrl);
                return Array.Empty<ArdSubtitleTrack>();
            }

            var json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            return ParseSubtitleTracks(json);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not read ARD subtitle tracks for '{Url}'.", itemWebsiteUrl);
            return Array.Empty<ArdSubtitleTrack>();
        }
    }

    /// <summary>
    /// Lists the subtitle tracks in a page-gateway response, from every "subtitles" array in it.
    /// </summary>
    /// <param name="json">The page-gateway response.</param>
    /// <returns>The tracks with a known language and a source, without duplicates.</returns>
    internal static IReadOnlyList<ArdSubtitleTrack> ParseSubtitleTracks(string json)
    {
        using var document = JsonDocument.Parse(json);
        var tracks = new List<ArdSubtitleTrack>();
        CollectTracks(document.RootElement, tracks);
        return tracks.Distinct().ToList();
    }

    private static void CollectTracks(JsonElement element, List<ArdSubtitleTrack> tracks)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (property.NameEquals("subtitles") && property.Value.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var entry in property.Value.EnumerateArray())
                        {
                            var track = ToTrack(entry);
                            if (track is not null)
                            {
                                tracks.Add(track);
                            }
                        }
                    }
                    else
                    {
                        CollectTracks(property.Value, tracks);
                    }
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    CollectTracks(item, tracks);
                }

                break;
        }
    }

    private static ArdSubtitleTrack? ToTrack(JsonElement entry)
    {
        if (entry.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var language = LanguageCodes.Normalize(GetString(entry, "languageCode"));
        if (language is null || !entry.TryGetProperty("sources", out var sources) || sources.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var urls = sources.EnumerateArray()
            .Select(source => source.ValueKind == JsonValueKind.Object ? GetString(source, "url") : null)
            .Where(url => !string.IsNullOrWhiteSpace(url))
            .Select(url => url!)
            .ToList();
        if (urls.Count == 0)
        {
            return null;
        }

        var kind = GetString(entry, "kind") ?? string.Empty;
        return new ArdSubtitleTrack(
            language,
            string.Equals(kind, "forced", StringComparison.OrdinalIgnoreCase),
            string.Equals(kind, "closed-captions", StringComparison.OrdinalIgnoreCase),
            urls.FirstOrDefault(IsWebVtt) ?? urls[0]);
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>
    /// Takes the item id (the crid) from an ardmediathek.de URL - always the last path segment.
    /// </summary>
    private static string? GetItemId(string? itemWebsiteUrl)
    {
        if (!Uri.TryCreate(itemWebsiteUrl, UriKind.Absolute, out var uri)
            || !uri.Host.EndsWith("ardmediathek.de", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var itemId = segments.Length > 0 ? segments[^1] : null;
        return itemId is { Length: >= 20 } ? itemId : null;
    }
}
