using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Sync;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <inheritdoc/>
public class UndefinedAudioLanguageBackfill : IUndefinedAudioLanguageBackfill
{
    private const string UndefinedSuffix = ".und.mka";

    private readonly IFFmpegService _ffmpegService;
    private readonly IAudioTrackEmbedder _embedder;
    private readonly ILogger<UndefinedAudioLanguageBackfill> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="UndefinedAudioLanguageBackfill"/> class.
    /// </summary>
    /// <param name="ffmpegService">The ffmpeg service.</param>
    /// <param name="embedder">Fills in the language of undetermined tracks built into a video.</param>
    /// <param name="logger">The logger.</param>
    public UndefinedAudioLanguageBackfill(IFFmpegService ffmpegService, IAudioTrackEmbedder embedder, ILogger<UndefinedAudioLanguageBackfill> logger)
    {
        _ffmpegService = ffmpegService;
        _embedder = embedder;
        _logger = logger;
    }

    /// <inheritdoc/>
    public async Task<int> BackfillAsync(string? directory, string? languageCode, bool recursive, IReadOnlyDictionary<string, string>? sourceOfFile, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(directory)
            || OriginalVersionLanguagePolicy.IsUndefined(languageCode)
            || !Directory.Exists(directory))
        {
            return 0;
        }

        var language = languageCode!.Trim();
        string[] candidates;
        try
        {
            candidates = Directory.GetFiles(
                directory,
                "*" + UndefinedSuffix,
                recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not scan '{Directory}' for undetermined audio tracks.", directory);
            return 0;
        }

        var updated = 0;
        var removed = 0;
        foreach (var source in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var destination = source[..^UndefinedSuffix.Length] + "." + language + ".mka";
            if (File.Exists(destination))
            {
                // The track already exists in the real language - a leftover from an earlier run,
                // which Jellyfin lists as a second, "undetermined" track. It goes only when it is the
                // same audio: from the same search result (versions in different languages of one
                // film last equally long, so the length alone does not tell) and of the same length.
                if (IsSameSource(source, destination, sourceOfFile)
                    && await IsSameLengthAsync(source, destination, cancellationToken).ConfigureAwait(false))
                {
                    File.Delete(source);
                    removed++;
                    _logger.LogInformation(
                        "Removed '{Source}': the same track is already there as '{Destination}'.",
                        source,
                        destination);
                    continue;
                }

                // From another result, of another length or not measurable: it may be something else,
                // left alone rather than deleting a file the user still has. Debug only - every run.
                _logger.LogDebug(
                    "Leaving '{Source}' as is: '{Destination}' already exists and is not shown to be the same audio.",
                    source,
                    destination);
                continue;
            }

            if (await RetagAsync(source, destination, language, cancellationToken).ConfigureAwait(false))
            {
                updated++;
            }
        }

        if (updated > 0)
        {
            _logger.LogInformation(
                "Filled in the language '{Language}' for {Count} previously undetermined audio track(s) in '{Directory}'.",
                language,
                updated,
                directory);
        }

        // Removed files count too: the caller then knows the library changed under the scanner.
        return updated + removed;
    }

    private static bool IsSameSource(string first, string second, IReadOnlyDictionary<string, string>? sourceOfFile) =>
        sourceOfFile is not null
        && sourceOfFile.TryGetValue(first, out var a)
        && sourceOfFile.TryGetValue(second, out var b)
        && !string.IsNullOrEmpty(a)
        && string.Equals(a, b, StringComparison.Ordinal);

    /// <summary>
    /// Tells whether two audio files last equally long, within a second.
    /// </summary>
    private async Task<bool> IsSameLengthAsync(string first, string second, CancellationToken cancellationToken)
    {
        var a = await _ffmpegService.GetMediaInfoAsync(first, cancellationToken).ConfigureAwait(false);
        var b = await _ffmpegService.GetMediaInfoAsync(second, cancellationToken).ConfigureAwait(false);
        return a?.Duration is { } da && b?.Duration is { } db && da > TimeSpan.Zero && Math.Abs((da - db).TotalSeconds) <= 1.0;
    }

    /// <inheritdoc/>
    public async Task<bool> BackfillEpisodeAsync(string? videoPath, string? languageCode, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(videoPath) || LanguageCodes.Normalize(languageCode) is not { } language)
        {
            return false;
        }

        var source = Path.ChangeExtension(videoPath, null) + UndefinedSuffix;
        var destination = Path.ChangeExtension(videoPath, null) + "." + language + ".mka";

        if (!File.Exists(source) || File.Exists(destination))
        {
            // Built into the video instead of next to it (synchronised to the picture).
            return !File.Exists(destination)
                && File.Exists(videoPath)
                && await _embedder.RetagUndefinedAsync(videoPath, language, isAudioDescription: false, cancellationToken).ConfigureAwait(false);
        }

        return await RetagAsync(source, destination, language, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Rewrites one file, writing the language into the file itself and only then removing the
    /// original - a failed remux must never cost the user the track they already had.
    /// </summary>
    /// <inheritdoc />
    public async Task<int> BackfillEmbeddedAsync(IEnumerable<string> videoPaths, string? languageCode, CancellationToken cancellationToken)
    {
        if (LanguageCodes.Normalize(languageCode) is not { } language || OriginalVersionLanguagePolicy.IsUndefined(language))
        {
            return 0;
        }

        var updated = 0;
        foreach (var videoPath in videoPaths.Distinct(StringComparer.Ordinal).Where(File.Exists))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await _embedder.RetagUndefinedAsync(videoPath, language, isAudioDescription: false, cancellationToken).ConfigureAwait(false))
            {
                updated++;
            }
        }

        return updated;
    }

    private async Task<bool> RetagAsync(string source, string destination, string language, CancellationToken cancellationToken)
    {
        // Unique per attempt. Two subscription passes can walk the same library at the same time -
        // in the log that prompted this, both retagged the same episode a tenth of a second apart -
        // and a shared temporary path means one pass moves the file away while the other is still
        // writing to it, which surfaced as a FileNotFoundException on the move.
        var temporary = destination + "." + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + ".mvdl-tmp";

        try
        {
            if (!File.Exists(source) || File.Exists(destination))
            {
                // A concurrent pass got here first. Not an error: the library ends up as intended.
                return false;
            }

            var success = await _ffmpegService
                .RetagAudioLanguageAsync(source, temporary, language, setOriginalLanguageTag: true, cancellationToken)
                .ConfigureAwait(false);

            if (!success || !File.Exists(temporary) || new FileInfo(temporary).Length == 0)
            {
                _logger.LogWarning("Could not rewrite '{Source}' with language '{Language}'; leaving it unchanged.", source, language);
                return false;
            }

            File.Move(temporary, destination);
            File.Delete(source);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (File.Exists(destination) && !File.Exists(source))
            {
                // The check above cannot close this window - the other pass can finish at any point
                // while this one runs ffmpeg. The outcome is the one that was wanted either way.
                _logger.LogDebug(ex, "'{Destination}' was already written by a concurrent pass.", destination);
                return false;
            }

            _logger.LogWarning(ex, "Could not replace '{Source}' with '{Destination}'.", source, destination);
            return false;
        }
        finally
        {
            if (File.Exists(temporary))
            {
                try
                {
                    File.Delete(temporary);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning(ex, "Could not delete the temporary file '{Path}'.", temporary);
                }
            }
        }
    }
}
