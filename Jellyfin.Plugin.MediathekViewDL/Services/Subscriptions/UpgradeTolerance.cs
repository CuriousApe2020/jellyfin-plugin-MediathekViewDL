using System;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;

/// <summary>
/// How far apart two versions of the same broadcast may be in length and still count as the same
/// cut: one frame. Within that, subtitles timed for one fit the other; anything more and the
/// upgrade replaces every file of the episode instead of keeping the subtitles.
/// </summary>
public static class UpgradeTolerance
{
    /// <summary>The number of frames two versions may differ by.</summary>
    public const int Frames = 1;

    /// <summary>The frame rate assumed when the file does not tell (German broadcasters: 25 fps).</summary>
    public const double DefaultFrameRate = 25;

    /// <summary>
    /// Returns the length difference <see cref="Frames"/> frames make at the given frame rate.
    /// </summary>
    /// <param name="frameRate">Frames per second; anything implausible falls back to <see cref="DefaultFrameRate"/>.</param>
    /// <returns>The tolerance, 0.04 s at 25 fps.</returns>
    public static TimeSpan For(double? frameRate)
    {
        var fps = frameRate is > 1 and < 300 ? frameRate.Value : DefaultFrameRate;
        return TimeSpan.FromSeconds(Frames / fps);
    }

    /// <summary>
    /// Checks whether two lengths are within the tolerance.
    /// </summary>
    /// <param name="a">One length.</param>
    /// <param name="b">The other length.</param>
    /// <param name="frameRate">The video's frame rate.</param>
    /// <returns>True when they differ by at most <see cref="Frames"/> frames.</returns>
    public static bool IsSameLength(TimeSpan a, TimeSpan b, double? frameRate) => (a - b).Duration() <= For(frameRate);
}
