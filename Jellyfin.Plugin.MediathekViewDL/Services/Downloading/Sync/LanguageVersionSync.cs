using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Sync;

/// <summary>
/// Measures how a language version of a film is shifted against the video it is to be added to.
/// </summary>
/// <remarks>
/// Scene cuts are read at the start, at a third, at two thirds and at the end of the reference and
/// looked for in the other version. The same shift everywhere means the other version's audio fits
/// the reference video once moved by it; a shift that changes means a different edit. Checking only
/// stretches keeps the cost to a few minutes of decoding per checkpoint instead of the whole film.
/// </remarks>
public partial class LanguageVersionSync : ILanguageVersionSync
{
    /// <summary>Length of a checkpoint in the reference, in seconds.</summary>
    internal const double Window = 240;

    /// <summary>
    /// Length of a checkpoint when the other version is read over the network: films cut often
    /// enough for two minutes, and every second is downloaded from the broadcaster.
    /// </summary>
    internal const double NetworkWindow = 120;

    /// <summary>Extra searched in the other version at the start: how much more it may have up front.</summary>
    internal const double StartMargin = 120;

    /// <summary>Extra searched around the expected spot at later checkpoints.</summary>
    internal const double Margin = 30;

    private const double SceneThreshold = 0.35;

    private readonly IFFmpegService _ffmpegService;
    private readonly ILogger<LanguageVersionSync> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="LanguageVersionSync"/> class.
    /// </summary>
    /// <param name="ffmpegService">The ffmpeg service.</param>
    /// <param name="logger">The logger.</param>
    public LanguageVersionSync(IFFmpegService ffmpegService, ILogger<LanguageVersionSync> logger)
    {
        _ffmpegService = ffmpegService;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task<SyncVerdict> MeasureAsync(string referencePath, string otherPath, CancellationToken cancellationToken) =>
        MeasureAsync(referencePath, otherPath, Window, cancellationToken);

    /// <inheritdoc />
    public async Task<SyncVerdict> MeasureAsync(string referencePath, string otherPath, double window, CancellationToken cancellationToken)
    {
        var reference = await _ffmpegService.GetMediaInfoAsync(referencePath, cancellationToken).ConfigureAwait(false);
        var other = await _ffmpegService.GetMediaInfoAsync(otherPath, cancellationToken).ConfigureAwait(false);
        if (reference?.Height is null || other?.Height is null
            || reference.Duration is not TimeSpan referenceLength || other.Duration is not TimeSpan otherLength)
        {
            _logger.LogInformation("Cannot compare '{Other}' with '{Reference}': one of them has no picture or no length.", otherPath, referencePath);
            return SyncVerdict.Unknown;
        }

        var frameRate = Math.Min(reference.FrameRate ?? 25, other.FrameRate ?? 25);
        var frame = 1 / Math.Max(frameRate, 1);
        var length = referenceLength.TotalSeconds;
        var lengthDifference = Math.Abs(otherLength.TotalSeconds - length);

        // Measured on the timeline the files get once in Matroska (as the video and the track are).
        var referenceLead = await ReadLeadAsync(referencePath, cancellationToken).ConfigureAwait(false);
        var otherLead = await ReadLeadAsync(otherPath, cancellationToken).ConfigureAwait(false);

        var offsets = new List<double?>();
        double? startOffset = null;
        foreach (var from in CheckpointStarts(length, window))
        {
            var to = Math.Min(from + window, length);
            double searchFrom, searchTo;
            if (offsets.Count == 0)
            {
                searchFrom = 0;
                searchTo = to + StartMargin + lengthDifference;
            }
            else
            {
                var expected = startOffset ?? 0;
                var margin = startOffset is null ? StartMargin + lengthDifference : Margin;
                searchFrom = Math.Max(0, from + expected - margin);
                searchTo = to + expected + margin;
            }

            var referenceCuts = Shift(await ReadCutsAsync(referencePath, from, to - from, cancellationToken).ConfigureAwait(false), referenceLead);
            var otherCuts = Shift(await ReadCutsAsync(otherPath, searchFrom, searchTo - searchFrom, cancellationToken).ConfigureAwait(false), otherLead);
            var offset = SceneCutOffset.Find(referenceCuts, otherCuts, searchFrom + otherLead, searchTo + otherLead, 1.5 * frame);
            offsets.Add(offset);
            startOffset ??= offsets.Count == 1 ? offset : null;
        }

        var verdict = SceneCutOffset.Decide(offsets, frame);
        _logger.LogInformation(
            "Compared '{Other}' with '{Reference}': {Kind}, offset {Offset:0.000} s (per checkpoint: {Checkpoints}).",
            otherPath,
            referencePath,
            verdict.Kind,
            verdict.Offset,
            string.Join(", ", offsets.Select(o => o?.ToString("0.000", CultureInfo.InvariantCulture) ?? "-")));
        return verdict;
    }

    /// <summary>
    /// The starts of the checkpoints in a reference of the given length: start, a third, two
    /// thirds and end; a short film is split in two halves instead.
    /// </summary>
    /// <param name="length">The reference length in seconds.</param>
    /// <param name="window">The checkpoint length in seconds.</param>
    /// <returns>The checkpoint starts in film order.</returns>
    internal static IReadOnlyList<double> CheckpointStarts(double length, double window = Window)
    {
        if (length <= 2 * window)
        {
            return [0, length / 2];
        }

        if (length <= 4 * window)
        {
            return [0, length - window];
        }

        return [0, (length / 3) - (window / 2), (2 * length / 3) - (window / 2), length - window];
    }

    /// <summary>
    /// Parses the frame times ffmpeg's showinfo filter printed, shifted by where reading began.
    /// </summary>
    /// <param name="ffmpegOutput">ffmpeg's error output.</param>
    /// <param name="from">Where reading began, in seconds.</param>
    /// <returns>The cut times in seconds, ascending.</returns>
    internal static IReadOnlyList<double> ParseCuts(string? ffmpegOutput, double from)
    {
        if (string.IsNullOrEmpty(ffmpegOutput))
        {
            return [];
        }

        return PtsTimeRegex().Matches(ffmpegOutput)
            .Select(m => double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) + from)
            .Order()
            .ToList();
    }

    /// <summary>
    /// Parses ffprobe's list of the first packets: how far the earliest lies before 0. An MP4 starts
    /// its audio with the encoder's priming samples at a negative time (1024 samples, 21 ms for AAC at
    /// 48 kHz); copied into Matroska everything moves later by that much. A video and a track file
    /// already in Matroska carry it, a broadcaster's MP4 measured directly does not - without this the
    /// offset came out one audio frame short.
    /// </summary>
    /// <param name="ffprobeOutput">"stream,pts" per packet.</param>
    /// <returns>The lead in seconds, 0 when nothing starts before 0.</returns>
    internal static double ParseLead(string? ffprobeOutput)
    {
        if (string.IsNullOrEmpty(ffprobeOutput))
        {
            return 0;
        }

        var earliest = ffprobeOutput
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split(',', StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length >= 2)
            .Select(parts => double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var pts) ? pts : double.NaN)
            .Where(pts => !double.IsNaN(pts))
            .DefaultIfEmpty(0)
            .Min();
        return Math.Max(0, -earliest);
    }

    private static IReadOnlyList<double> Shift(IReadOnlyList<double> cuts, double by) =>
        by == 0 ? cuts : cuts.Select(c => c + by).ToList();

    private async Task<double> ReadLeadAsync(string path, CancellationToken cancellationToken)
    {
        string[] args = ["-v", "error", "-show_entries", "packet=stream_index,pts_time", "-read_intervals", "%+#20", "-of", "csv=p=0", path];
        var result = await _ffmpegService.ExecuteFFmpegAsync(args, cancellationToken, useProbe: true).ConfigureAwait(false);
        return result.ExitCode == 0 ? ParseLead(result.Output) : 0;
    }

    private async Task<IReadOnlyList<double>> ReadCutsAsync(string path, double from, double length, CancellationToken cancellationToken)
    {
        if (length <= 0)
        {
            return [];
        }

        var args = new List<string>
        {
            "-nostdin",
            "-hide_banner",
            "-ss",
            from.ToString("0.###", CultureInfo.InvariantCulture),
            "-t",
            length.ToString("0.###", CultureInfo.InvariantCulture),
        };
        args.AddRange(FFmpegTransfer.ReconnectArguments(path));
        args.AddRange(
        [
            "-i",
            path,
            "-an",
            "-sn",
            "-dn",
            "-vf",
            $"scale=320:-2,select='gt(scene,{SceneThreshold.ToString(CultureInfo.InvariantCulture)})',showinfo",
            "-f",
            "null",
            "-"
        ]);

        var result = await _ffmpegService.ExecuteFFmpegAsync(args, cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            _logger.LogDebug("Reading scene cuts of '{Path}' at {From} s failed with exit code {ExitCode}.", path, from, result.ExitCode);
            return [];
        }

        return ParseCuts(result.Error, from);
    }

    [GeneratedRegex(@"pts_time:\s*(-?\d+(?:\.\d+)?)")]
    private static partial Regex PtsTimeRegex();
}
