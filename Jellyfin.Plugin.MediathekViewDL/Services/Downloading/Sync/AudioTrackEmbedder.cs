using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Sync;

/// <summary>
/// Builds the audio of another language version into a video, moved by the measured offset.
/// Nothing is re-encoded.
/// </summary>
/// <remarks>
/// Built in, not next to it as a ".eng.mka": ffmpeg - and Jellyfin, which plays through it - starts
/// every separate input at 0, so an offset stored in a separate file would be lost. Inside the video
/// the track keeps its place. Tested with real ffmpeg on click tracks: both directions land within
/// 10 ms (the measuring resolution), the video's own timeline stays as it was.
/// </remarks>
public class AudioTrackEmbedder : IAudioTrackEmbedder
{
    private readonly IFFmpegService _ffmpegService;
    private readonly ILogger<AudioTrackEmbedder> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="AudioTrackEmbedder"/> class.
    /// </summary>
    /// <param name="ffmpegService">The ffmpeg service.</param>
    /// <param name="logger">The logger.</param>
    public AudioTrackEmbedder(IFFmpegService ffmpegService, ILogger<AudioTrackEmbedder> logger)
    {
        _ffmpegService = ffmpegService;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<bool> EmbedAsync(EmbedAudioRequest request, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(request.OutputPath) ?? string.Empty;
        var audioPath = Path.Combine(directory, $"{Guid.NewGuid():N}.mka.mvdl-tmp");
        try
        {
            // 1. The other version's audio on its own. A positive offset means it has more at the
            //    start: cut that off here, on the output side - only there does ffmpeg drop the packets
            //    before the point exactly (on the input side it jumps back to a video keyframe).
            var extract = new List<string> { "-nostdin", "-i", request.SourcePath, "-map", "0:a:0" };
            if (request.Offset > 0)
            {
                extract.AddRange(["-ss", Seconds(request.Offset)]);
            }

            extract.AddRange(["-c", "copy", "-f", "matroska", "-y", audioPath]);
            var extracted = await _ffmpegService.ExecuteFFmpegAsync(extract, cancellationToken).ConfigureAwait(false);
            if (extracted.ExitCode != 0 || !File.Exists(audioPath))
            {
                _logger.LogWarning("Could not take the audio out of '{Source}' (ffmpeg exit code {ExitCode}).", request.SourcePath, extracted.ExitCode);
                return false;
            }

            // 2. Into the video, keeping every timestamp as it is (-copyts): the video's timeline stays,
            //    a cut-off track keeps its fraction of a packet, a later-starting one is moved by the offset.
            var main = await _ffmpegService.GetMediaInfoAsync(request.VideoPath, cancellationToken).ConfigureAwait(false);
            var shift = (main?.StartTime ?? 0) + Math.Max(0, -request.Offset);
            var audioIndex = await CountAudioStreamsAsync(request.VideoPath, cancellationToken).ConfigureAwait(false);
            if (audioIndex is not int index)
            {
                return false;
            }

            var embed = new List<string> { "-nostdin", "-copyts", "-i", request.VideoPath };
            if (shift != 0)
            {
                embed.AddRange(["-itsoffset", Seconds(shift)]);
            }

            embed.AddRange(["-i", audioPath, "-map", "0", "-map", "1:a:0", "-c", "copy"]);
            embed.AddRange(TrackMetadata(request, index));
            embed.AddRange(["-f", "matroska", "-y", request.OutputPath]);
            var embedded = await _ffmpegService.ExecuteFFmpegAsync(embed, cancellationToken).ConfigureAwait(false);
            if (embedded.ExitCode != 0 || !File.Exists(request.OutputPath))
            {
                _logger.LogWarning("Could not build the audio of '{Source}' into '{Video}' (ffmpeg exit code {ExitCode}).", request.SourcePath, request.VideoPath, embedded.ExitCode);
                return false;
            }

            return true;
        }
        finally
        {
            if (File.Exists(audioPath))
            {
                File.Delete(audioPath);
            }
        }
    }

    /// <inheritdoc />
    public async Task<bool> ContainsTrackAsync(string videoPath, string languageCode, CancellationToken cancellationToken)
    {
        string[] args = ["-v", "error", "-select_streams", "a", "-show_entries", $"stream_tags=language,{EmbeddedAudioTrack.SourceTag}", "-of", "csv=p=0", videoPath];
        var result = await _ffmpegService.ExecuteFFmpegAsync(args, cancellationToken, useProbe: true).ConfigureAwait(false);
        return result.ExitCode == 0 && HasPluginTrack(result.Output, languageCode);
    }

    /// <summary>
    /// Reads ffprobe's list of audio track tags ("language,source" per line; a track without the
    /// plugin's source tag has only its language).
    /// </summary>
    /// <param name="ffprobeOutput">The list.</param>
    /// <param name="languageCode">The language looked for.</param>
    /// <returns>True if a track of that language carries the plugin's source tag.</returns>
    internal static bool HasPluginTrack(string ffprobeOutput, string languageCode) =>
        ffprobeOutput
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split(',', 2))
            .Any(parts => parts.Length == 2
                && string.Equals(parts[0], languageCode, StringComparison.OrdinalIgnoreCase)
                && parts[1].Length > 0);

    /// <summary>
    /// The metadata of the added track: language, dispositions, cleared broadcaster labels, and where
    /// it came from - so later runs know the plugin added it and can build it again.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="index">The index of the new track among the audio tracks.</param>
    /// <returns>The ffmpeg options.</returns>
    internal static IReadOnlyList<string> TrackMetadata(EmbedAudioRequest request, int index)
    {
        var stream = $"s:a:{index.ToString(CultureInfo.InvariantCulture)}";
        var args = new List<string>
        {
            $"-metadata:{stream}",
            $"language={request.LanguageCode}",
            $"-metadata:{stream}",
            $"{EmbeddedAudioTrack.SourceTag}={request.SourceUrl}",
            $"-metadata:{stream}",
            $"{EmbeddedAudioTrack.OffsetTag}={Seconds(request.Offset)}",
        };

        if (request.CleanLabel)
        {
            args.AddRange([$"-metadata:{stream}", "title=", $"-metadata:{stream}", "HANDLER_NAME="]);
        }

        var dispositions = new List<string>();
        if (request.IsOriginal)
        {
            dispositions.Add("original");
        }

        if (request.IsAudioDescription)
        {
            dispositions.Add("visual_impaired");
        }

        args.AddRange([$"-disposition:a:{index.ToString(CultureInfo.InvariantCulture)}", dispositions.Count > 0 ? string.Join("+", dispositions) : "0"]);
        return args;
    }

    private static string Seconds(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    private async Task<int?> CountAudioStreamsAsync(string path, CancellationToken cancellationToken)
    {
        string[] args = ["-v", "error", "-select_streams", "a", "-show_entries", "stream=index", "-of", "csv=p=0", path];
        var result = await _ffmpegService.ExecuteFFmpegAsync(args, cancellationToken, useProbe: true).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            _logger.LogWarning("Could not list the audio tracks of '{Path}'.", path);
            return null;
        }

        return result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length;
    }
}
