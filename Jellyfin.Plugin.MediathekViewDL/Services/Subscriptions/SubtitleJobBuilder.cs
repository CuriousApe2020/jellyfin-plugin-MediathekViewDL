using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using MediathekView.Api.Models;

using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;

/// <summary>
/// Adds the subtitles a subscription wants to a download job - for a new download as well as for a
/// quality upgrade that has to fetch them again.
/// </summary>
public class SubtitleJobBuilder
{
    private readonly IHlsSubtitleTrackReader _hlsReader;
    private readonly IArdSubtitleTrackReader _ardReader;
    private readonly IUrlValidationService _urlValidation;
    private readonly ILogger<SubtitleJobBuilder> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="SubtitleJobBuilder"/> class.
    /// </summary>
    /// <param name="hlsReader">Reads the subtitle tracks a broadcaster's HLS stream offers.</param>
    /// <param name="ardReader">Reads the subtitle tracks ARD lists for an item.</param>
    /// <param name="urlValidation">Checks whether a derived subtitle address exists.</param>
    /// <param name="logger">The logger.</param>
    public SubtitleJobBuilder(IHlsSubtitleTrackReader hlsReader, IArdSubtitleTrackReader ardReader, IUrlValidationService urlValidation, ILogger<SubtitleJobBuilder> logger)
    {
        _hlsReader = hlsReader;
        _ardReader = ardReader;
        _urlValidation = urlValidation;
        _logger = logger;
    }

    /// <summary>
    /// Adds the item's subtitles. The most precise source wins: the subtitle tracks listed in the
    /// HLS stream (arte), else the tracks ARD's page-gateway lists, each with language and kind.
    /// Only where neither has any does MediathekView's own subtitle file count - and of those only a
    /// file whose name tells its language and kind (ZDF's "_hoh_deu_") is filtered; any other is
    /// downloaded as before. Filtering keeps the languages from <see cref="GetWantedSubtitleLanguages"/>
    /// and honors the accessibility switch for subtitles for the hard of hearing.
    /// </summary>
    /// <param name="subscription">The subscription whose settings decide which subtitles are wanted.</param>
    /// <param name="job">The job to add the subtitles to; its audio tracks count as wanted languages.</param>
    /// <param name="item">The search result.</param>
    /// <param name="videoUrl">The video URL the job downloads (read for HLS subtitle tracks).</param>
    /// <param name="paths">Where the job writes its files.</param>
    /// <param name="mainLanguage">The main track's language.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task AddSubtitlesAsync(
        Subscription subscription,
        DownloadJob job,
        ResultItemDto item,
        string videoUrl,
        DownloadPaths paths,
        string? mainLanguage,
        CancellationToken cancellationToken)
    {
        var wanted = GetWantedSubtitleLanguages(subscription.Download, job, mainLanguage);

        // Tagged file names ("Title.deu.sdh.vtt") need a file to sit next to.
        var canHoldTracks = paths.MainType is FileType.Video or FileType.Strm;
        var basePath = Path.ChangeExtension(paths.MainFilePath, null);
        if (canHoldTracks)
        {
            if (await AddStreamSubtitlesAsync(subscription, job, item, videoUrl, basePath, wanted, cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            if (await AddArdSubtitlesAsync(subscription, job, item, basePath, wanted, cancellationToken).ConfigureAwait(false))
            {
                return;
            }
        }

        // Jellyfin does not read TTML: the ".ttml" is dead weight when the same subtitle is there as
        // WebVTT. That address is derived from the TTML one (MediathekView lists only one), so it is
        // asked for first - a broadcaster without it keeps its TTML rather than ending up with none.
        var skipTtml = false;
        if (subscription.Download.SkipTtmlSubtitles
            && item.SubtitleUrls.Any(s => s.Type == SubtitleType.TTML)
            && item.SubtitleUrls.FirstOrDefault(s => s.Type == SubtitleType.WEBVTT) is { } webVtt)
        {
            skipTtml = await _urlValidation.ValidateUrlAsync(webVtt.Url, cancellationToken).ConfigureAwait(false);
        }

        foreach (var sub in item.SubtitleUrls)
        {
            if (sub.Type == SubtitleType.Unknown)
            {
                continue;
            }

            if (skipTtml && sub.Type == SubtitleType.TTML)
            {
                continue;
            }

            var extension = sub.Type == SubtitleType.WEBVTT ? ".vtt" : Path.GetExtension(paths.SubtitleFilePath);
            string destination;
            if (canHoldTracks && ZdfSubtitleUrl.TryGetHearingImpairedLanguage(sub.Url, out var zdfLanguage))
            {
                if (!IsSubtitleWanted(subscription, wanted, zdfLanguage!, isHearingImpaired: true))
                {
                    continue;
                }

                destination = basePath + "." + SubtitleFileNames.Tag(zdfLanguage!, false, true) + extension;
            }
            else
            {
                destination = Path.ChangeExtension(paths.SubtitleFilePath, extension);
            }

            AddItem(job, new DownloadItem { SourceUrl = sub.Url, DestinationPath = destination, JobType = DownloadType.SubtitleDownload });
        }
    }

    /// <summary>
    /// Adds the wanted subtitle tracks listed in the item's HLS stream.
    /// </summary>
    /// <returns>True if the stream lists subtitle tracks at all, whether or not any was wanted.</returns>
    private async Task<bool> AddStreamSubtitlesAsync(
        Subscription subscription,
        DownloadJob job,
        ResultItemDto item,
        string videoUrl,
        string basePath,
        HashSet<string> wanted,
        CancellationToken cancellationToken)
    {
        var tracks = await _hlsReader.GetSubtitleTracksAsync(videoUrl, cancellationToken).ConfigureAwait(false);
        if (tracks.Count == 0)
        {
            return false;
        }

        foreach (var track in tracks)
        {
            var destination = basePath + "." + track.FileNameTag + ".vtt";
            if (!IsSubtitleWanted(subscription, wanted, track.LanguageCode, track.IsHearingImpaired) || IsInJob(job, destination))
            {
                continue;
            }

            var fileUrl = await _hlsReader.ResolveSubtitleFileUrlAsync(track, cancellationToken).ConfigureAwait(false);
            if (fileUrl is not null)
            {
                AddItem(job, new DownloadItem { SourceUrl = fileUrl, DestinationPath = destination, Language = track.LanguageCode, JobType = DownloadType.SubtitleDownload });
            }
        }

        _logger.LogDebug("'{Title}' lists {Count} subtitle track(s) in its stream; wanted languages: {Languages}.", item.Title, tracks.Count, string.Join(", ", wanted));
        return true;
    }

    /// <summary>
    /// Adds the wanted subtitle tracks ARD lists for the item.
    /// </summary>
    /// <returns>True if ARD lists subtitle tracks at all, whether or not any was wanted.</returns>
    private async Task<bool> AddArdSubtitlesAsync(
        Subscription subscription,
        DownloadJob job,
        ResultItemDto item,
        string basePath,
        HashSet<string> wanted,
        CancellationToken cancellationToken)
    {
        // Only worth a request when MediathekView saw a subtitle at all.
        if (item.SubtitleUrls.Count == 0)
        {
            return false;
        }

        var tracks = await _ardReader.GetSubtitleTracksAsync(item.UrlWebsite, cancellationToken).ConfigureAwait(false);
        if (tracks.Count == 0)
        {
            return false;
        }

        foreach (var track in tracks)
        {
            var destination = basePath + "." + track.FileNameTag + track.Extension;
            if (IsSubtitleWanted(subscription, wanted, track.LanguageCode, track.IsHearingImpaired) && !IsInJob(job, destination))
            {
                AddItem(job, new DownloadItem { SourceUrl = track.Url, DestinationPath = destination, Language = track.LanguageCode, JobType = DownloadType.SubtitleDownload });
            }
        }

        _logger.LogDebug("ARD lists {Count} subtitle track(s) for '{Title}'; wanted languages: {Languages}.", tracks.Count, item.Title, string.Join(", ", wanted));
        return true;
    }

    private static bool IsSubtitleWanted(Subscription subscription, HashSet<string> wanted, string languageCode, bool isHearingImpaired) =>
        wanted.Contains(languageCode) && (!isHearingImpaired || subscription.Accessibility.DownloadHearingImpairedSubtitles);

    private static bool IsInJob(DownloadJob job, string destination) =>
        job.DownloadItems.Any(existing => string.Equals(existing.DestinationPath, destination, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Collects the subtitle languages a job wants: the languages of its audio - the main track and
    /// every extracted audio track - plus the configured additional ones.
    /// </summary>
    /// <param name="settings">The subscription's download settings.</param>
    /// <param name="job">The job whose audio tracks count.</param>
    /// <param name="mainLanguage">The main track's language.</param>
    /// <returns>Normalized three-letter codes.</returns>
    public static HashSet<string> GetWantedSubtitleLanguages(BaseDownloadSettings settings, DownloadJob job, string? mainLanguage)
    {
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var main = LanguageCodes.Normalize(mainLanguage);
        if (main is not null)
        {
            wanted.Add(main);
        }

        foreach (var audio in job.DownloadItems.Where(i => i.JobType == DownloadType.AudioExtraction))
        {
            var language = LanguageCodes.Normalize(audio.Language);
            if (language is not null)
            {
                wanted.Add(language);
            }
        }

        if (settings.SubtitleLanguageMode == SubtitleLanguageMode.AudioAndSelectedLanguages)
        {
            wanted.UnionWith(LanguageCodes.ParseList(settings.AdditionalSubtitleLanguages));
        }

        return wanted;
    }

    private static void AddItem(DownloadJob job, DownloadItem item)
    {
        if (!IsInJob(job, item.DestinationPath))
        {
            job.DownloadItems.Add(item);
        }
    }
}
