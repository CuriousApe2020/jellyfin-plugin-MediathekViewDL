using System.Collections.Generic;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Sync;

/// <summary>
/// How two language versions of a film relate in time.
/// </summary>
/// <param name="Kind">What was found.</param>
/// <param name="Offset">For <see cref="SyncKind.Constant"/>: where the other version's time 0 lies in the reference, in seconds - a cut at t in the reference is at t + offset in the other.</param>
/// <param name="Checkpoints">The offset measured per checkpoint, for the log.</param>
public sealed record SyncVerdict(SyncKind Kind, double Offset, IReadOnlyList<double?> Checkpoints)
{
    /// <summary>Gets the verdict when the offset could not be measured.</summary>
    public static SyncVerdict Unknown { get; } = new(SyncKind.Unknown, 0, []);

    /// <summary>One shift fits the whole film.</summary>
    /// <param name="offset">The shift in seconds.</param>
    /// <param name="checkpoints">The offset per checkpoint.</param>
    /// <returns>The verdict.</returns>
    public static SyncVerdict Constant(double offset, IReadOnlyList<double?> checkpoints) => new(SyncKind.Constant, offset, checkpoints);

    /// <summary>The shift changes along the film: the versions are cut differently.</summary>
    /// <param name="checkpoints">The offset per checkpoint.</param>
    /// <returns>The verdict.</returns>
    public static SyncVerdict DifferentEdit(IReadOnlyList<double?> checkpoints) => new(SyncKind.DifferentEdit, 0, checkpoints);
}
