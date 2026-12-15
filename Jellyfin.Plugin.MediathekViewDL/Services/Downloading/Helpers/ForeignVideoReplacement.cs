using System;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Helpers;

/// <summary>
/// Finishes a German video that took the place of one in another language.
/// </summary>
public static class ForeignVideoReplacement
{
    /// <summary>
    /// Removes the old video once its audio is in the new one, and sorts out the files next to it:
    /// tracks the new video now holds go, everything else moves along - to the new video, or to the
    /// old version's own file when it was kept because it is cut differently.
    /// </summary>
    /// <param name="job">The finished job.</param>
    /// <param name="logger">The logger.</param>
    public static void Complete(DownloadJob job, ILogger logger)
    {
        var oldVideo = job.ReplacesForeignVideo;
        var newVideo = job.DownloadItems.FirstOrDefault(i => i.JobType == DownloadType.FFmpegDownload)?.DestinationPath ?? job.ReplacementTarget;
        var audioItem = job.DownloadItems.FirstOrDefault(i => i.JobType == DownloadType.AudioExtraction && string.Equals(i.SourceUrl, oldVideo, StringComparison.Ordinal));
        if (oldVideo is null || newVideo is null || audioItem is null || !File.Exists(newVideo))
        {
            return;
        }

        var directory = Path.GetDirectoryName(oldVideo) ?? string.Empty;
        var oldBase = Path.GetFileNameWithoutExtension(oldVideo);

        // Cut differently, the old version was moved to "Title - Englisch.mkv": its files go with it.
        var keptAs = !File.Exists(oldVideo)
            && string.Equals(Path.GetExtension(audioItem.DestinationPath), ".mkv", StringComparison.OrdinalIgnoreCase)
            && File.Exists(audioItem.DestinationPath)
            ? audioItem.DestinationPath
            : null;
        var targetBase = Path.GetFileNameWithoutExtension(keptAs ?? newVideo);

        if (keptAs is null && File.Exists(oldVideo))
        {
            File.Delete(oldVideo);
            logger.LogInformation("Replaced '{Old}' with the German version '{New}'; its '{Language}' audio is built in.", oldVideo, newVideo, audioItem.Language);
        }

        var companions = Directory.EnumerateFiles(directory)
            .Where(f =>
            {
                var name = Path.GetFileName(f);
                return name.StartsWith(oldBase + ".", StringComparison.Ordinal)
                    || name.StartsWith(oldBase + " [", StringComparison.Ordinal)
                    || name.StartsWith(oldBase + "-thumb.", StringComparison.Ordinal);
            })
            .ToList();

        foreach (var file in companions)
        {
            var name = Path.GetFileName(file);
            var extension = Path.GetExtension(file);
            var trackLanguage = Path.GetExtension(Path.GetFileNameWithoutExtension(file)).TrimStart('.');
            var isPlainTrack = string.Equals(extension, ".mka", StringComparison.OrdinalIgnoreCase) && !name.Contains(" [", StringComparison.Ordinal);

            // German and the old video's language are in the new video now; a second copy next to it
            // would only show up as a duplicate track. The new job wrote its own NFO.
            if (keptAs is null
                && ((isPlainTrack && (trackLanguage == "deu" || string.Equals(trackLanguage, audioItem.Language, StringComparison.OrdinalIgnoreCase)))
                    || string.Equals(extension, ".nfo", StringComparison.OrdinalIgnoreCase)))
            {
                File.Delete(file);
                continue;
            }

            var target = Path.Combine(directory, targetBase + name[oldBase.Length..]);
            if (File.Exists(target))
            {
                // The new video brought its own (subtitles, preview image).
                File.Delete(file);
                continue;
            }

            File.Move(file, target);
        }
    }
}
