using System.Collections.Generic;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;

/// <summary>
/// A better version of a film or episode, downloaded next to the old one and then either put in its
/// place or kept beside it as a second version.
/// </summary>
/// <param name="OldVideoPath">The video on disk now.</param>
/// <param name="NewVideoPath">Where the better version is downloaded ("Film - 1080p.mkv").</param>
/// <param name="ReplaceOld">
/// True when the better version brings everything the old one has (every language, no foreign
/// subtitles or tracks): it then takes the old one's place and names. False keeps both.
/// </param>
/// <param name="OldLabel">The old version's label for Jellyfin's version list, e.g. "720p".</param>
/// <param name="OldFiles">The plugin's files of the old version, removed when it is replaced.</param>
/// <param name="KeptBecause">Why both are kept, for the log; null when the old one is replaced.</param>
public sealed record VersionUpgrade(
    string OldVideoPath,
    string NewVideoPath,
    bool ReplaceOld,
    string OldLabel,
    IReadOnlyList<string> OldFiles,
    string? KeptBecause);
