using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Sync;

/// <summary>
/// Lists the tracks of a video, with what the plugin noted on the audio tracks it built in.
/// </summary>
public static class VideoTracks
{
    /// <summary>
    /// Lists the tracks of <paramref name="path"/>.
    /// </summary>
    /// <param name="ffmpegService">The ffmpeg service.</param>
    /// <param name="path">The video.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The tracks, or null when they could not be listed.</returns>
    public static async Task<IReadOnlyList<VideoTrack>?> ListAsync(IFFmpegService ffmpegService, string path, CancellationToken cancellationToken)
    {
        string[] args = ["-v", "error", "-show_entries", "stream=index,codec_type:stream_tags:stream_disposition=visual_impaired", "-of", "json", path];
        var result = await ffmpegService.ExecuteFFmpegAsync(args, cancellationToken, useProbe: true).ConfigureAwait(false);
        return result.ExitCode == 0 ? Parse(result.Output) : null;
    }

    /// <summary>
    /// Reads ffprobe's JSON list of streams.
    /// </summary>
    /// <param name="json">ffprobe's output.</param>
    /// <returns>The tracks, or null when the output is not readable.</returns>
    internal static IReadOnlyList<VideoTrack>? Parse(string json)
    {
        ProbeOutput? output;
        try
        {
            output = JsonSerializer.Deserialize<ProbeOutput>(json);
        }
        catch (JsonException)
        {
            return null;
        }

        if (output?.Streams is null)
        {
            return null;
        }

        return output.Streams
            .Select(s =>
            {
                var tags = s.Tags is null
                    ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, string>(s.Tags, StringComparer.OrdinalIgnoreCase);
                return new VideoTrack(
                    s.Index,
                    s.CodecType ?? string.Empty,
                    tags.TryGetValue("language", out var language) ? LanguageCodes.Normalize(language) : null,
                    // The offset tag is always written; an empty source (synchronised by sound, source
                    // unknown) still marks the plugin's track.
                    tags.TryGetValue(EmbeddedAudioTrack.SourceTag, out var source) && source.Length > 0
                        ? source
                        : tags.ContainsKey(EmbeddedAudioTrack.OffsetTag) ? EmbeddedAudioTrack.UnknownSource : null,
                    s.Disposition is not null && s.Disposition.TryGetValue("visual_impaired", out var ad) && ad == 1);
            })
            .ToList();
    }

    private sealed record ProbeOutput
    {
        [JsonPropertyName("streams")]
        public List<ProbeStream>? Streams { get; init; }
    }

    private sealed record ProbeStream
    {
        [JsonPropertyName("index")]
        public int Index { get; init; }

        [JsonPropertyName("codec_type")]
        public string? CodecType { get; init; }

        [JsonPropertyName("disposition")]
        public Dictionary<string, int>? Disposition { get; init; }

        [JsonPropertyName("tags")]
        public Dictionary<string, string>? Tags { get; init; }
    }
}
