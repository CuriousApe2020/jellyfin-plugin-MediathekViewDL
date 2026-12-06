using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Sync;

/// <summary>
/// Finds how far one video is shifted against another from the times of their scene cuts.
/// </summary>
/// <remarks>
/// Language versions of a film share the picture, so their cuts fall on the same frames - only
/// shifted when one version has a few seconds more at the start (a channel ident, a longer intro).
/// The shift that lines up the most cuts is the offset; a frame-exact one, since cuts sit on frames.
/// </remarks>
internal static class SceneCutOffset
{
    /// <summary>Fewest lined-up cuts that count as a match; fewer could be coincidence.</summary>
    internal const int MinMatches = 3;

    /// <summary>Share of the reference cuts (inside the other window) that must line up.</summary>
    internal const double MinMatchedShare = 0.6;

    /// <summary>
    /// Finds the offset that lines up the cuts of <paramref name="reference"/> with those of
    /// <paramref name="other"/>: a cut at time t in the reference is at t + offset in the other.
    /// </summary>
    /// <param name="reference">Cut times of the reference video, in seconds.</param>
    /// <param name="other">Cut times of the other video, in seconds.</param>
    /// <param name="otherFrom">Start of the stretch of the other video that was searched.</param>
    /// <param name="otherTo">End of the stretch of the other video that was searched.</param>
    /// <param name="tolerance">How far two cuts may lie apart and still be the same (about a frame).</param>
    /// <returns>The offset in seconds, or null when no shift lines up enough cuts.</returns>
    internal static double? Find(IReadOnlyList<double> reference, IReadOnlyList<double> other, double otherFrom, double otherTo, double tolerance)
    {
        if (reference.Count < MinMatches || other.Count < MinMatches)
        {
            return null;
        }

        double? best = null;
        var bestMatches = 0;
        var bestSpread = double.MaxValue;
        foreach (var a in reference)
        {
            foreach (var b in other)
            {
                var candidate = b - a;
                var diffs = MatchedDifferences(reference, other, candidate, tolerance);
                if (diffs.Count < bestMatches)
                {
                    continue;
                }

                var refined = Median(diffs);
                var spread = diffs.Sum(d => Math.Abs(d - refined));
                if (diffs.Count > bestMatches || spread < bestSpread)
                {
                    best = refined;
                    bestMatches = diffs.Count;
                    bestSpread = spread;
                }
            }
        }

        if (best is not double offset || bestMatches < MinMatches)
        {
            return null;
        }

        // Only cuts that could appear in the searched stretch of the other video count.
        var comparable = reference.Count(a => a + offset >= otherFrom - tolerance && a + offset <= otherTo + tolerance);
        return comparable > 0 && (double)bestMatches / comparable >= MinMatchedShare ? offset : null;
    }

    /// <summary>
    /// Decides from the offsets measured at several points of the film whether one shift fits all.
    /// </summary>
    /// <param name="offsets">The offset per checkpoint in film order, null where it could not be measured.</param>
    /// <param name="tolerance">How far offsets may differ and still be the same (about a frame).</param>
    /// <returns>The verdict.</returns>
    internal static SyncVerdict Decide(IReadOnlyList<double?> offsets, double tolerance)
    {
        var measured = offsets.OfType<double>().ToList();
        if (measured.Count == 0)
        {
            return SyncVerdict.Unknown;
        }

        var first = measured[0];
        if (measured.Any(o => Math.Abs(o - first) > tolerance))
        {
            return SyncVerdict.DifferentEdit(offsets);
        }

        // One checkpoint alone does not show that nothing was cut out later on. The start is often not
        // measurable (dark opening titles); then three agreeing checkpoints are needed, since an edit
        // before the first of them would go unseen.
        var needed = offsets.Count > 0 && offsets[0] is not null ? 2 : 3;
        return measured.Count >= needed ? SyncVerdict.Constant(Median(measured), offsets) : new SyncVerdict(SyncKind.Unknown, 0, offsets);
    }

    private static List<double> MatchedDifferences(IReadOnlyList<double> reference, IReadOnlyList<double> other, double offset, double tolerance)
    {
        var diffs = new List<double>();
        var j = 0;
        foreach (var a in reference)
        {
            var target = a + offset;
            while (j < other.Count && other[j] < target - tolerance)
            {
                j++;
            }

            if (j < other.Count && Math.Abs(other[j] - target) <= tolerance)
            {
                diffs.Add(other[j] - a);
                j++;
            }
        }

        return diffs;
    }

    private static double Median(List<double> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }
}
