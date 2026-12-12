using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Sync;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Helpers;

/// <summary>
/// The file moves that finish a <see cref="VersionUpgrade"/>.
/// </summary>
/// <remarks>
/// Jellyfin 12 groups versions by name: in a film's folder every file starting with the folder name
/// followed by " - " is a version of that film, the one named exactly like the folder being the
/// default; episodes are grouped by their number, a version with a resolution in its name ("1080p")
/// listed first.
/// </remarks>
public static partial class VersionUpgradeFiles
{
    /// <summary>
    /// The name the versions of a video are derived from: its name without a resolution label
    /// ("Film - 720p" becomes "Film"), so a later upgrade does not stack labels.
    /// </summary>
    /// <param name="videoPath">The video.</param>
    /// <returns>The base name, without directory and extension.</returns>
    public static string VersionBase(string videoPath) =>
        ResolutionLabelRegex().Replace(Path.GetFileNameWithoutExtension(videoPath), string.Empty);

    /// <summary>
    /// The path of a version of <paramref name="videoPath"/> with the given label: "Film - 1080p.mkv".
    /// </summary>
    /// <param name="videoPath">The video.</param>
    /// <param name="label">The label, e.g. "1080p".</param>
    /// <returns>The path.</returns>
    public static string VersionPath(string videoPath, string label) =>
        Path.Combine(Path.GetDirectoryName(videoPath) ?? string.Empty, $"{VersionBase(videoPath)} - {label}.mkv");

    /// <summary>
    /// Whether the video is laid out like a film for Jellyfin: named exactly like its folder. Only
    /// then decides the name which version is the default, and the old one must be renamed to let the
    /// better one lead.
    /// </summary>
    /// <param name="videoPath">The video.</param>
    /// <returns>True for a film's main file.</returns>
    public static bool IsFilmLayout(string videoPath) =>
        string.Equals(Path.GetFileName(Path.GetDirectoryName(videoPath)), Path.GetFileNameWithoutExtension(videoPath), StringComparison.Ordinal);

    /// <summary>
    /// Finishes a downloaded better version: replaces the old one, or keeps both.
    /// </summary>
    /// <param name="plan">The upgrade.</param>
    /// <param name="items">The job's items; their paths are updated to where the files end up.</param>
    /// <param name="logger">The logger.</param>
    public static void Complete(VersionUpgrade plan, IEnumerable<DownloadItem> items, ILogger logger)
    {
        var directory = Path.GetDirectoryName(plan.NewVideoPath) ?? string.Empty;
        var oldBase = Path.GetFileNameWithoutExtension(plan.OldVideoPath);
        var newBase = Path.GetFileNameWithoutExtension(plan.NewVideoPath);
        var itemList = items.ToList();

        if (plan.ReplaceOld)
        {
            foreach (var file in plan.OldFiles.Where(File.Exists))
            {
                File.Delete(file);
            }

            // The better version takes the old one's names - unless the old one was itself a labelled
            // version ("Film - 720p"), then the new one keeps its own label.
            if (string.Equals(VersionBase(plan.OldVideoPath), oldBase, StringComparison.Ordinal))
            {
                UpdatePaths(itemList, RenameByPrefix(directory, newBase, oldBase, null, logger));
            }

            logger.LogInformation("Replaced '{Old}' with the better version; every language and subtitle came along.", plan.OldVideoPath);
            return;
        }

        if (IsFilmLayout(plan.OldVideoPath))
        {
            // The film's default version is the file named like the folder: renamed, the old one makes
            // room, and Jellyfin lists the versions by resolution, the better one first.
            var oldLabelled = $"{oldBase} - {plan.OldLabel}";
            var nfo = Path.Combine(directory, oldBase + ".nfo");
            if (File.Exists(nfo) && !File.Exists(Path.Combine(directory, newBase + ".nfo")))
            {
                File.Copy(nfo, Path.Combine(directory, newBase + ".nfo"));
            }

            // The preview image shows the same broadcast: the better version gets a copy, the old one
            // keeps its own under the new name.
            foreach (var thumb in Directory.EnumerateFiles(directory, oldBase + "-thumb.*").ToList())
            {
                var newThumb = Path.Combine(directory, newBase + Path.GetFileName(thumb)[oldBase.Length..]);
                if (!File.Exists(newThumb))
                {
                    File.Copy(thumb, newThumb);
                }
            }

            var languageVersions = plan.OldFiles.Where(f => Path.GetFileName(f).StartsWith(oldBase + " - ", StringComparison.Ordinal)).ToList();
            RenameByPrefix(directory, oldBase, oldLabelled, languageVersions, logger);
        }

        logger.LogInformation("Kept '{Old}' next to the better version '{New}': {Reason}.", plan.OldVideoPath, plan.NewVideoPath, plan.KeptBecause);
    }

    /// <summary>
    /// Removes what a failed or cancelled better version left behind; the old one stays as it was.
    /// </summary>
    /// <param name="plan">The upgrade.</param>
    /// <param name="items">The job's items.</param>
    public static void Discard(VersionUpgrade plan, IEnumerable<DownloadItem> items)
    {
        var files = items
            .Select(i => EmbeddedAudioTrack.TryParse(i.DestinationPath, out var video, out _) ? video : i.DestinationPath)
            .Append(plan.NewVideoPath)
            .Where(f => !string.Equals(f, plan.OldVideoPath, StringComparison.Ordinal) && !plan.OldFiles.Contains(f, StringComparer.Ordinal))
            .Distinct(StringComparer.Ordinal);
        foreach (var file in files.Where(File.Exists))
        {
            File.Delete(file);
        }
    }

    /// <summary>
    /// Renames the files of one version to another base name: "Film - 1080p.deu.ttml" to
    /// "Film.deu.ttml" and so on. Files with the base followed by ".", " [" or "-thumb." belong to it, files with
    /// " - " only when listed (that pattern is also how other versions are named).
    /// </summary>
    /// <returns>Old path to new path for every file moved.</returns>
    private static Dictionary<string, string> RenameByPrefix(string directory, string fromBase, string toBase, IReadOnlyList<string>? alsoWithDash, ILogger logger)
    {
        var moved = new Dictionary<string, string>(StringComparer.Ordinal);
        var files = Directory.EnumerateFiles(directory)
            .Where(f =>
            {
                var name = Path.GetFileName(f);
                return string.Equals(Path.GetFileNameWithoutExtension(f), fromBase, StringComparison.Ordinal)
                    || name.StartsWith(fromBase + ".", StringComparison.Ordinal)
                    || name.StartsWith(fromBase + " [", StringComparison.Ordinal)
                    || name.StartsWith(fromBase + "-thumb.", StringComparison.Ordinal)
                    || (alsoWithDash is null
                        ? name.StartsWith(fromBase + " - ", StringComparison.Ordinal)
                        : alsoWithDash.Contains(f, StringComparer.Ordinal));
            })
            .ToList();

        foreach (var file in files)
        {
            var target = Path.Combine(directory, toBase + Path.GetFileName(file)[fromBase.Length..]);
            if (File.Exists(target))
            {
                logger.LogWarning("Not renaming '{File}': '{Target}' exists already.", file, target);
                continue;
            }

            File.Move(file, target);
            moved[file] = target;
        }

        return moved;
    }

    private static void UpdatePaths(List<DownloadItem> items, Dictionary<string, string> moved)
    {
        foreach (var item in items)
        {
            if (moved.TryGetValue(item.DestinationPath, out var target))
            {
                item.DestinationPath = target;
            }
            else if (EmbeddedAudioTrack.TryParse(item.DestinationPath, out var video, out var language) && moved.TryGetValue(video, out var movedVideo))
            {
                item.DestinationPath = EmbeddedAudioTrack.HistoryPath(movedVideo, language);
            }
        }
    }

    [GeneratedRegex(@" - \d{3,4}p$")]
    private static partial Regex ResolutionLabelRegex();
}
