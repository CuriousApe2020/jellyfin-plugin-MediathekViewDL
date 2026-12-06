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
/// Measures how an audio track of another language is shifted against the video's own audio - by
/// sound alone, from files on disk, with nothing downloaded.
/// </summary>
/// <remarks>
/// Dubbed versions share music and sound effects; only the voices differ. Where something starts -
/// a door, a shot, the music - the loudness jumps in both tracks at the same moment. Those jumps are
/// compared at the start, a third, two thirds and the end; the shift that lines them up is the offset.
/// It only counts when it stands out clearly at every checkpoint and is the same everywhere: two
/// unrelated tracks give scattered shifts that do not stand out, and fail.
/// </remarks>
public partial class AudioTrackSync : IAudioTrackSync
{
    /// <summary>Envelope resolution in seconds.</summary>
    internal const double Hop = 0.01;

    /// <summary>Length of a checkpoint in the video, in seconds.</summary>
    internal const double Window = 120;

    /// <summary>How much more the other track may have at the start.</summary>
    internal const double StartMargin = 120;

    /// <summary>Extra searched around the expected spot at later checkpoints.</summary>
    internal const double Margin = 30;

    /// <summary>Lowest correlation that counts.</summary>
    internal const double MinScore = 0.08;

    /// <summary>How much the best shift must stand out from the next best one elsewhere.</summary>
    internal const double MinRatio = 1.4;

    /// <summary>How far a checkpoint may lie from the others and still agree.</summary>
    internal const double Agreement = 0.03;

    /// <summary>How far a single checkpoint may be off before the tracks count as not lining up at all.</summary>
    internal const double MaxOutlier = 0.15;

    private readonly IFFmpegService _ffmpegService;
    private readonly ILogger<AudioTrackSync> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="AudioTrackSync"/> class.
    /// </summary>
    /// <param name="ffmpegService">The ffmpeg service.</param>
    /// <param name="logger">The logger.</param>
    public AudioTrackSync(IFFmpegService ffmpegService, ILogger<AudioTrackSync> logger)
    {
        _ffmpegService = ffmpegService;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<SyncVerdict> MeasureAsync(string videoPath, string trackPath, CancellationToken cancellationToken)
    {
        var video = await _ffmpegService.GetMediaInfoAsync(videoPath, cancellationToken).ConfigureAwait(false);
        var track = await _ffmpegService.GetMediaInfoAsync(trackPath, cancellationToken).ConfigureAwait(false);
        if (video?.Duration is not TimeSpan videoLength || track?.Duration is not TimeSpan trackLength)
        {
            return SyncVerdict.Unknown;
        }

        var length = videoLength.TotalSeconds;
        var lengthDifference = Math.Abs(trackLength.TotalSeconds - length);
        var offsets = new List<double?>();
        double? startOffset = null;
        foreach (var from in Checkpoints(length))
        {
            var to = Math.Min(from + Window, length);
            double lagMin, lagMax;
            if (offsets.Count == 0)
            {
                lagMin = -(Margin + lengthDifference);
                lagMax = StartMargin + lengthDifference;
            }
            else
            {
                var expected = startOffset ?? 0;
                var margin = startOffset is null ? StartMargin + lengthDifference : Margin;
                lagMin = expected - margin;
                lagMax = expected + margin;
            }

            var reference = await ReadEnvelopeAsync(videoPath, from, to - from, cancellationToken).ConfigureAwait(false);
            var otherFrom = Math.Max(0, from + lagMin);
            var other = await ReadEnvelopeAsync(trackPath, otherFrom, (to + lagMax) - otherFrom, cancellationToken).ConfigureAwait(false);
            var match = BestLag(reference, other, lagMin, lagMax);
            var offset = match is { } m && m.Score >= MinScore && m.Score >= MinRatio * Math.Max(m.NextBest, 1e-6) ? m.Lag : (double?)null;
            offsets.Add(offset);
            if (offsets.Count == 1)
            {
                startOffset = offset;
            }
        }

        var verdict = Decide(offsets);
        _logger.LogInformation(
            "Compared the sound of '{Track}' with '{Video}': {Kind}, offset {Offset:0.000} s (per checkpoint: {Checkpoints}).",
            trackPath,
            videoPath,
            verdict.Kind,
            verdict.Offset,
            string.Join(", ", offsets.Select(o => o?.ToString("0.000", CultureInfo.InvariantCulture) ?? "-")));
        return verdict;
    }

    /// <summary>
    /// Decides from the shifts of the checkpoints. Real films measure a few milliseconds apart and now
    /// and then one checkpoint is off (a scene full of dialogue); what counts is that most checkpoints
    /// agree and none is far off. Differing shifts from sound are no proof of a different edit, so a
    /// clear disagreement leaves the decision to the picture.
    /// </summary>
    /// <param name="offsets">The shift per checkpoint, null where none stood out.</param>
    /// <returns>Constant with the median of the agreeing checkpoints; else unknown.</returns>
    internal static SyncVerdict Decide(IReadOnlyList<double?> offsets)
    {
        var measured = offsets.OfType<double>().ToList();
        if (measured.Count < 2)
        {
            return new SyncVerdict(SyncKind.Unknown, 0, offsets);
        }

        var median = Median(measured);
        var agreeing = measured.Where(o => Math.Abs(o - median) <= Agreement).ToList();

        // Without the start, more must agree: an edit before the first measured checkpoint would go unseen.
        var needed = offsets.Count > 0 && offsets[0] is not null ? 2 : 3;
        if (agreeing.Count < needed
            || agreeing.Count * 3 < measured.Count * 2
            || measured.Any(o => Math.Abs(o - median) > MaxOutlier))
        {
            return new SyncVerdict(SyncKind.Unknown, 0, offsets);
        }

        return SyncVerdict.Constant(Median(agreeing), offsets);
    }

    private static double Median(List<double> values)
    {
        var sorted = values.Order().ToList();
        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }

    /// <summary>The starts of the checkpoints: start, a third, two thirds and end.</summary>
    /// <param name="length">The video length in seconds.</param>
    /// <returns>The checkpoint starts.</returns>
    internal static IReadOnlyList<double> Checkpoints(double length) =>
        length <= 2 * Window
            ? [0, Math.Max(0, length - Window)]
            : [0, (length / 3) - (Window / 2), (2 * length / 3) - (Window / 2), length - Window];

    /// <summary>
    /// Turns a loudness curve into "where something starts": the rise of loudness from one step to
    /// the next, standardised so that loud and quiet tracks weigh the same.
    /// </summary>
    /// <param name="levels">Loudness per step in dB.</param>
    /// <returns>The onset strength per step.</returns>
    internal static double[] Onsets(IReadOnlyList<double> levels)
    {
        var onsets = new double[levels.Count];
        for (var i = 1; i < levels.Count; i++)
        {
            onsets[i] = Math.Max(0, levels[i] - levels[i - 1]);
        }

        if (onsets.Length == 0)
        {
            return onsets;
        }

        var mean = onsets.Average();
        var deviation = Math.Sqrt(onsets.Sum(o => (o - mean) * (o - mean)) / onsets.Length);
        if (deviation == 0)
        {
            return new double[onsets.Length];
        }

        for (var i = 0; i < onsets.Length; i++)
        {
            onsets[i] = (onsets[i] - mean) / deviation;
        }

        return onsets;
    }

    /// <summary>
    /// Finds the shift that lines up the onsets of <paramref name="reference"/> with those of
    /// <paramref name="other"/>: a moment at t in the reference is at t + lag in the other.
    /// </summary>
    /// <param name="reference">The reference envelope.</param>
    /// <param name="other">The other envelope.</param>
    /// <param name="lagMin">Smallest shift tried, in seconds.</param>
    /// <param name="lagMax">Largest shift tried, in seconds.</param>
    /// <returns>The best shift (refined between steps), its score and the best score more than 0.1 s away; null without data.</returns>
    internal static (double Lag, double Score, double NextBest)? BestLag(Envelope reference, Envelope other, double lagMin, double lagMax)
    {
        if (reference.Levels.Count < 100 || other.Levels.Count < 100)
        {
            return null;
        }

        var a = Onsets(reference.Levels);
        var b = Onsets(other.Levels);
        var first = (int)Math.Round(lagMin / Hop);
        var last = (int)Math.Round(lagMax / Hop);
        var scores = new double[last - first + 1];
        for (var k = 0; k < scores.Length; k++)
        {
            var lag = (first + k) * Hop;
            var shift = (int)Math.Round((reference.Start + lag - other.Start) / Hop);
            double sum = 0;
            var count = 0;
            var from = Math.Max(0, -shift);
            var to = Math.Min(a.Length, b.Length - shift);
            for (var i = from; i < to; i++)
            {
                sum += a[i] * b[i + shift];
                count++;
            }

            scores[k] = count > a.Length / 2 ? sum / count : double.NegativeInfinity;
        }

        var best = 0;
        for (var k = 1; k < scores.Length; k++)
        {
            if (scores[k] > scores[best])
            {
                best = k;
            }
        }

        if (double.IsNegativeInfinity(scores[best]))
        {
            return null;
        }

        var exclusion = (int)Math.Round(0.1 / Hop);
        var nextBest = scores.Where((s, k) => Math.Abs(k - best) > exclusion && !double.IsNegativeInfinity(s)).DefaultIfEmpty(0).Max();

        // Between the steps: the peak of the parabola through the best score and its neighbours.
        var refined = (double)best;
        if (best > 0 && best < scores.Length - 1
            && !double.IsNegativeInfinity(scores[best - 1]) && !double.IsNegativeInfinity(scores[best + 1]))
        {
            var denominator = scores[best - 1] - (2 * scores[best]) + scores[best + 1];
            if (denominator < 0)
            {
                refined += 0.5 * (scores[best - 1] - scores[best + 1]) / denominator;
            }
        }

        return ((first + refined) * Hop, scores[best], nextBest);
    }

    /// <summary>
    /// Parses ffmpeg's printout of the loudness per step: "pts_time:t" followed by the RMS level.
    /// </summary>
    /// <param name="output">ffmpeg's printout.</param>
    /// <param name="from">Where reading began, in seconds.</param>
    /// <returns>The envelope.</returns>
    internal static Envelope ParseEnvelope(string? output, double from)
    {
        if (string.IsNullOrEmpty(output))
        {
            return new Envelope(from, []);
        }

        double? start = null;
        var levels = new List<double>();
        foreach (Match match in LevelRegex().Matches(output))
        {
            start ??= double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) + from;
            var value = match.Groups[2].Value;
            levels.Add(double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var level) && !double.IsNaN(level)
                ? Math.Max(-100, level)
                : -100);
        }

        return new Envelope(start ?? from, levels);
    }

    private async Task<Envelope> ReadEnvelopeAsync(string path, double from, double length, CancellationToken cancellationToken)
    {
        if (length <= 0)
        {
            return new Envelope(from, []);
        }

        var samples = (int)Math.Round(8000 * Hop);
        string[] args =
        [
            "-nostdin", "-v", "error",
            "-ss", from.ToString("0.###", CultureInfo.InvariantCulture),
            "-t", length.ToString("0.###", CultureInfo.InvariantCulture),
            "-i", path,
            "-map", "0:a:0",
            "-af", $"aresample=8000,pan=mono|c0=c0,asetnsamples=n={samples.ToString(CultureInfo.InvariantCulture)}:p=0,astats=metadata=1:reset=1:measure_overall=RMS_level:measure_perchannel=none,ametadata=print:key=lavfi.astats.Overall.RMS_level:file=-",
            "-f", "null", "-"
        ];
        var result = await _ffmpegService.ExecuteFFmpegAsync(args, cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            _logger.LogDebug("Reading the loudness of '{Path}' at {From} s failed with exit code {ExitCode}.", path, from, result.ExitCode);
            return new Envelope(from, []);
        }

        return ParseEnvelope(result.Output, from);
    }

    [GeneratedRegex(@"pts_time:\s*(-?\d+(?:\.\d+)?)\s*\r?\n\s*lavfi\.astats\.Overall\.RMS_level=(\S+)")]
    private static partial Regex LevelRegex();

    /// <summary>
    /// A loudness curve: one level in dB per <see cref="Hop"/>, the first at <see cref="Start"/>.
    /// </summary>
    /// <param name="Start">Time of the first level in seconds.</param>
    /// <param name="Levels">The levels.</param>
    internal sealed record Envelope(double Start, IReadOnlyList<double> Levels);
}
