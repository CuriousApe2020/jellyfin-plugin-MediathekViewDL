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
    public async Task<SyncVerdict> MeasureAsync(string referencePath, string otherPath, CancellationToken cancellationToken)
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

        var offsets = new List<double?>();
        double? startOffset = null;
        foreach (var from in CheckpointStarts(length))
        {
            var to = Math.Min(from + Window, length);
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

            var referenceCuts = await ReadCutsAsync(referencePath, from, to - from, cancellationToken).ConfigureAwait(false);
            var otherCuts = await ReadCutsAsync(otherPath, searchFrom, searchTo - searchFrom, cancellationToken).ConfigureAwait(false);
            var offset = SceneCutOffset.Find(referenceCuts, otherCuts, searchFrom, searchTo, 1.5 * frame);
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
    /// <returns>The checkpoint starts in film order.</returns>
    internal static IReadOnlyList<double> CheckpointStarts(double length)
    {
        if (length <= 2 * Window)
        {
            return [0, length / 2];
        }

        if (length <= 4 * Window)
        {
            return [0, length - Window];
        }

        return [0, (length / 3) - (Window / 2), (2 * length / 3) - (Window / 2), length - Window];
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
