using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Library;
using Jellyfin.Plugin.MediathekViewDL.Services.Metadata;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;

/// <summary>
/// Service for handling ffmpeg operations.
/// </summary>
public class FFmpegService : IFFmpegService
{
    private readonly ILogger<FFmpegService> _logger;
    private readonly IMediaEncoder _mediaEncoder;
    private readonly IUrlValidationService _urlValidationService;

    private static readonly Regex DurationRegex = new Regex(@"Duration:\s+(\d{2}:\d{2}:\d{2}\.\d+)", RegexOptions.Compiled);
    private static readonly Regex TimeRegex = new Regex(@"time=(\d{2}:\d{2}:\d{2}\.\d+)", RegexOptions.Compiled);
    private static readonly Regex BitrateRegex = new Regex(@"bitrate=\s*([\d\.]+\s*\w+/s)", RegexOptions.Compiled);
    private static readonly Regex SpeedRegex = new Regex(@"speed=\s*([\d\.]+x)", RegexOptions.Compiled);

    /// <summary>
    /// Initializes a new instance of the <see cref="FFmpegService"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="mediaEncoder">The MediaEncoder.</param>
    /// <param name="urlValidationService">The UrlValidationService.</param>
    public FFmpegService(ILogger<FFmpegService> logger, IMediaEncoder mediaEncoder, IUrlValidationService urlValidationService)
    {
        _logger = logger;
        _mediaEncoder = mediaEncoder;
        _urlValidationService = urlValidationService;
    }

    /// <inheritdoc />
    public async Task<bool> ExtractAudioAsync(string tempVideoPath, string outputAudioPath, string languageCode, IProgress<double> progress, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Extracting audio from '{Input}' to '{Output}' with language '{Lang}'", tempVideoPath, outputAudioPath, languageCode);
        if (string.IsNullOrWhiteSpace(_mediaEncoder.EncoderPath))
        {
            _logger.LogError("FFmpeg encoder path is not configured.");
            return false;
        }

        // Build ffmpeg arguments
        string[] args = ["-i", tempVideoPath, "-vn", "-acodec", "copy", "-metadata:s:a:0", $"language={languageCode}", "-f", "matroska", "-y", outputAudioPath];
        // Execute ffmpeg
        var res = await ExecuteFFmpegAsync(args, cancellationToken, false, progress).ConfigureAwait(false);

        return res.ExitCode == 0;
    }

    /// <inheritdoc />
    public async Task<bool> ExtractAudioFromWebAsync(string videoUrl, string outputAudioPath, string languageCode, bool setOriginalLanguageTag, bool isAudioDescription, bool cleanAudioTrackLabel, IProgress<double> progress, CancellationToken cancellationToken)
    {
        try
        {
            if (!await _urlValidationService.ValidateUrlAsync(videoUrl, cancellationToken).ConfigureAwait(false))
            {
                _logger.LogError("URL validation failed for '{Url}'", videoUrl);
                return false;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "URL validation threw exception for '{Url}'", videoUrl);
            return false;
        }

        _logger.LogInformation("Extracting audio from '{Input}' to '{Output}' with language '{Lang}'", videoUrl, outputAudioPath, languageCode);

        // Build ffmpeg arguments
        var args = new List<string>(FFmpegTransfer.ReconnectArguments(videoUrl))
        {
            "-i",
            videoUrl,
            "-vn",
            "-acodec",
            "copy",
            "-metadata:s:a:0",
            $"language={languageCode}"
        };

        if (cleanAudioTrackLabel)
        {
            // Clear both the source's own title and its embedded MP4 "handler name" atom (mapped to
            // this tag by ffmpeg's MKV muxer, and the field Jellyfin actually displays). With both
            // empty, Jellyfin synthesizes its own clean, correctly-localized track label from the
            // codec/channel/language info it already reads from the file - nothing needs to be written
            // here, only cleared.
            args.Add("-metadata:s:a:0");
            args.Add("title=");
            args.Add("-metadata:s:a:0");
            args.Add("HANDLER_NAME=");
        }

        var dispositions = new List<string>();

        if (setOriginalLanguageTag)
        {
            dispositions.Add("original");
        }

        if (isAudioDescription)
        {
            dispositions.Add("visual_impaired");
        }

        if (dispositions.Count > 0)
        {
            args.Add("-disposition:a:0");
            args.Add(string.Join("+", dispositions));
        }

        args.Add("-f");
        args.Add("matroska");
        args.Add("-y"); // Force overwrite Temp Path.
        args.Add(outputAudioPath);

        var res = await ExecuteFFmpegAsync(args, cancellationToken, false, progress).ConfigureAwait(false);
        return res.ExitCode == 0 && IsCompleteTransfer(res.Error, videoUrl);
    }

    /// <inheritdoc />
    public async Task<bool> RetagAudioLanguageAsync(string inputAudioPath, string outputAudioPath, string languageCode, bool setOriginalLanguageTag, CancellationToken cancellationToken)
    {
        if (!File.Exists(inputAudioPath))
        {
            _logger.LogError("Cannot retag '{Input}': file does not exist.", inputAudioPath);
            return false;
        }

        _logger.LogInformation("Retagging audio '{Input}' as language '{Lang}'.", inputAudioPath, languageCode);

        var args = new List<string>
        {
            "-i",
            inputAudioPath,

            // Stream copy: this only rewrites container metadata, it never re-encodes the audio.
            "-map",
            "0",
            "-c",
            "copy",
            "-metadata:s:a:0",
            $"language={languageCode}"
        };

        if (setOriginalLanguageTag)
        {
            args.Add("-disposition:a:0");
            args.Add("original");
        }

        args.Add("-f");
        args.Add("matroska");
        args.Add("-y");
        args.Add(outputAudioPath);

        var res = await ExecuteFFmpegAsync(args, cancellationToken, false).ConfigureAwait(false);
        return res.ExitCode == 0;
    }

    /// <inheritdoc />
    public async Task<LocalMediaInfo?> GetMediaInfoAsync(string urlOrPath, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(urlOrPath))
        {
            _logger.LogError("URL or path cannot be null or empty.");
            return null;
        }

        string actualUrlOrPath = urlOrPath;
        if (urlOrPath.EndsWith(".strm", StringComparison.OrdinalIgnoreCase) && File.Exists(urlOrPath))
        {
            try
            {
                actualUrlOrPath = (await File.ReadAllTextAsync(urlOrPath, cancellationToken).ConfigureAwait(false)).Trim();
                _logger.LogDebug("Read URL from .strm file: {Url}", actualUrlOrPath);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Failed to read .strm file at {Path}", urlOrPath);
                return null;
            }
        }

        _logger.LogDebug("Probing media info for '{UrlOrPath}' ", actualUrlOrPath);

        // Security check: If it's not a verified local file path, it must be a valid URL
        if (!File.Exists(actualUrlOrPath))
        {
            // A cancelled run is not a broken URL: let the cancellation stop the caller.
            try
            {
                if (!await _urlValidationService.ValidateUrlAsync(actualUrlOrPath, cancellationToken).ConfigureAwait(false))
                {
                    _logger.LogError("Validation failed for '{Input}' (not a local file and URL validation failed)", actualUrlOrPath);
                    return null;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Validation threw exception for '{Input}'", actualUrlOrPath);
                return null;
            }
        }

        // Arguments to get stream info in JSON format
        // We remove -select_streams v:0 to support audio-only files
        string[] args =
        [
            "-v", "error",
            "-show_entries", "stream=width,height,duration,codec_type,avg_frame_rate,bit_rate:format=duration,size,bit_rate,start_time",
            "-of", "json",
            actualUrlOrPath
        ];

        var res = await ExecuteFFmpegAsync(args, cancellationToken, true).ConfigureAwait(false);

        if (res.ExitCode != 0)
        {
            _logger.LogWarning("ffprobe failed for '{UrlOrPath}' with exit code {ExitCode}. Error: {Error}", actualUrlOrPath, res.ExitCode, res.Error);
            return null;
        }

        if (string.IsNullOrWhiteSpace(res.Output))
        {
            _logger.LogWarning("ffprobe returned empty output for '{UrlOrPath}'.", actualUrlOrPath);
            return null;
        }

        var result = JsonSerializer.Deserialize<FfprobeOutput>(res.Output);

        if (result?.Streams == null || result.Streams.Count == 0)
        {
            _logger.LogWarning("No streams found for '{UrlOrPath}' or JSON parsing failed.", actualUrlOrPath);
            return null;
        }

        // Prefer video stream for width/height, but take duration from any stream or format
        var videoStream = result.Streams.FirstOrDefault(s => s.CodecType == "video");
        var firstStream = result.Streams[0];
        var format = result.Format;

        TimeSpan? duration = null;

        // Try to get duration from format first (usually most reliable)
        if (double.TryParse(format?.Duration, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var formatDuration))
        {
            duration = TimeSpan.FromSeconds(formatDuration);
        }
        else
        {
            // Fallback to streams
            foreach (var stream in result.Streams)
            {
                if (double.TryParse(stream.Duration, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var streamDuration))
                {
                    duration = TimeSpan.FromSeconds(streamDuration);
                    break;
                }
            }
        }

        long? fileSize = null;
        if (long.TryParse(format?.Size, out var formatSize))
        {
            fileSize = formatSize;
        }
        else if (File.Exists(urlOrPath))
        {
            // Fallback for local files if ffprobe doesn't provide size
            try
            {
                fileSize = new FileInfo(urlOrPath).Length;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not get file size for local file '{UrlOrPath}'.", urlOrPath);
            }
        }

        return new LocalMediaInfo
        {
            FilePath = urlOrPath,
            Width = videoStream?.Width,
            Height = videoStream?.Height,
            Duration = duration,
            FileSize = fileSize,
            FrameRate = ParseFrameRate(videoStream?.AvgFrameRate),
            AudioBitRate = ParseAudioBitRate(result.Streams, format),
            StartTime = double.TryParse(format?.StartTime, NumberStyles.Float, CultureInfo.InvariantCulture, out var startTime) ? startTime : null
        };
    }

    /// <summary>
    /// Reads ffprobe's frame rate fraction ("25/1", "30000/1001").
    /// </summary>
    /// <param name="fraction">The fraction as ffprobe prints it.</param>
    /// <returns>Frames per second, or null when unknown ("0/0") or unreadable.</returns>
    internal static double? ParseFrameRate(string? fraction)
    {
        var parts = fraction?.Split('/');
        if (parts is not { Length: 2 }
            || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var numerator)
            || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var denominator)
            || numerator <= 0
            || denominator <= 0)
        {
            return null;
        }

        return numerator / denominator;
    }

    /// <inheritdoc />
    public async Task<bool> DownloadFileAsync(string url, string outputPath, int readRate, IProgress<double> progress, CancellationToken cancellationToken, string audioLanguageCode = "deu", bool cleanAudioTrackLabel = false, Metadata.MediaMetadata? metadata = null)
    {
        try
        {
            if (!await _urlValidationService.ValidateUrlAsync(url, cancellationToken).ConfigureAwait(false))
            {
                _logger.LogError("URL validation failed for '{Url}'", url);
                return false;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "URL validation threw exception for '{Url}'", url);
            return false;
        }

        _logger.LogInformation("Downloading media from '{Url}' to '{Output}'", url, outputPath);

        var args = new List<string>();

        // M3U8/HLS streams need protocol whitelist
        if (url.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
        {
            args.Add("-protocol_whitelist");
            args.Add("file,http,https,tcp,tls");
        }

        if (readRate > 0)
        {
            args.Add("-readrate");
            args.Add(readRate.ToString(CultureInfo.InvariantCulture));
        }

        args.AddRange(FFmpegTransfer.ReconnectArguments(url));
        args.Add("-i");
        args.Add(url);

        if (metadata is not null)
        {
            var metadataJson = MediaMetadataKeys.Serialize(metadata);
            args.Add("-metadata");
            args.Add($"{MediaMetadataKeys.MetadataKey}={metadataJson}");
        }

        if (cleanAudioTrackLabel)
        {
            // Clear the broadcaster's own encoder title (e.g. "Hessischer Rundfunk mp4toolbox 1.17.1")
            // and its embedded MP4 "handler name" atom (mapped to this tag by ffmpeg's MKV muxer, and
            // the field Jellyfin actually displays). With both empty, Jellyfin synthesizes its own
            // clean, correctly-localized track label from the codec/channel/language info it already
            // reads from the file - nothing needs to be written here, only cleared.
            args.Add("-metadata:s:a");
            args.Add("title=");
            args.Add("-metadata:s:a");
            args.Add("HANDLER_NAME=");
        }

        args.Add("-metadata:s:a:0");
        args.Add($"language={audioLanguageCode}");
        args.Add("-c");
        args.Add("copy");
        args.Add("-f");
        args.Add("matroska");
        args.Add("-y");
        args.Add(outputPath);

        var res = await ExecuteFFmpegAsync(args, cancellationToken, false, progress).ConfigureAwait(false);

        if (res.ExitCode != 0)
        {
            _logger.LogError(
                "FFmpeg download failed with exit code {ExitCode}. Error output (last 2000 chars): {Error}",
                res.ExitCode,
                res.Error?.Length > 2000 ? res.Error[^2000..] : res.Error);
            return false;
        }

        return IsCompleteTransfer(res.Error, url);
    }

    /// <summary>
    /// Checks that ffmpeg got the whole source: it exits with code 0 even when the connection broke
    /// off midway, see <see cref="FFmpegTransfer"/>.
    /// </summary>
    private bool IsCompleteTransfer(string? ffmpegOutput, string url)
    {
        if (FFmpegTransfer.FindShortfall(ffmpegOutput) is not (TimeSpan expected, TimeSpan reached))
        {
            return true;
        }

        _logger.LogWarning(
            "The transfer from '{Url}' broke off at {Reached} of {Expected}; discarding the incomplete file. The next run tries again.",
            url,
            reached,
            expected);
        return false;
    }

    /// <inheritdoc />
    public async Task<(int ExitCode, string Output, string Error)> ExecuteFFmpegAsync(IEnumerable<string> args, CancellationToken cancellationToken, bool useProbe = false, IProgress<double>? progress = null)
    {
        string? executablePath = useProbe ? _mediaEncoder.ProbePath : _mediaEncoder.EncoderPath;
        string toolName = useProbe ? "FFprobe" : "FFmpeg";

        if (string.IsNullOrWhiteSpace(executablePath))
        {
            _logger.LogError("{ToolName} path is not configured.", toolName);
            return (-1, string.Empty, $"{toolName} path is not configured.");
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (var arg in FFmpegTransfer.WithReadTimeout(args, useProbe))
        {
            startInfo.ArgumentList.Add(arg);
        }

        using var process = new Process();
        process.StartInfo = startInfo;

        var onExitHandler = GetProcessExitHandler(process);

        try
        {
            process.Start();

            AppDomain.CurrentDomain.ProcessExit += onExitHandler;

            using var registration = cancellationToken.Register(() =>
            {
                KillProcess(process);
            });

            if (progress != null)
            {
                var outputBuilder = new StringBuilder();
                var errorBuilder = new StringBuilder();
                TimeSpan totalDuration = TimeSpan.Zero;

                process.OutputDataReceived += (sender, e) =>
                {
                    if (e.Data != null)
                    {
                        outputBuilder.AppendLine(e.Data);
                    }
                };

                process.ErrorDataReceived += (sender, e) =>
                {
                    if (e.Data != null)
                    {
                        errorBuilder.AppendLine(e.Data);
                        var parseResult = ParseLine(e.Data);
                        ParseProgress(parseResult, progress, ref totalDuration);
                    }
                };

                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

                return (process.ExitCode, outputBuilder.ToString(), errorBuilder.ToString());
            }
            else
            {
                var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
                var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);

                await Task.WhenAll(outputTask, errorTask, process.WaitForExitAsync(cancellationToken)).ConfigureAwait(false);

                return (process.ExitCode, await outputTask.ConfigureAwait(false), await errorTask.ConfigureAwait(false));
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("{ToolName} execution cancelled.", toolName);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error executing {ToolName}.", toolName);
            return (-1, string.Empty, ex.Message);
        }
        finally
        {
            AppDomain.CurrentDomain.ProcessExit -= onExitHandler;
            KillProcess(process);
        }
    }

    private void ParseProgress(ParseResult parseResult, IProgress<double> progress, ref TimeSpan totalDuration)
    {
        // Check for duration
        if (totalDuration == TimeSpan.Zero)
        {
            totalDuration = parseResult.TotalDuration;
        }

        // Check for time
        if (totalDuration != TimeSpan.Zero && parseResult.CurrentTime != TimeSpan.Zero)
        {
            var percentage = (parseResult.CurrentTime.TotalSeconds / totalDuration.TotalSeconds) * 100;
            if (percentage > 100)
            {
                percentage = 100;
            }

            progress.Report(percentage);
        }
    }

    private ParseResult ParseLine(string line)
    {
        var parseResult = new ParseResult();

        // Parse Total Duration
        var matchTotal = DurationRegex.Match(line);
        if (matchTotal.Success)
        {
            if (TimeSpan.TryParse(matchTotal.Groups[1].Value, CultureInfo.InvariantCulture, out var duration))
            {
                parseResult.TotalDuration = duration;
            }
        }

        // Parse Current Time
        var matchTime = TimeRegex.Match(line);
        if (matchTime.Success)
        {
            if (TimeSpan.TryParse(matchTime.Groups[1].Value, CultureInfo.InvariantCulture, out var currentTime))
            {
                parseResult.CurrentTime = currentTime;
            }
        }

        // Parse Bitrate
        var matchBitrate = BitrateRegex.Match(line);
        if (matchBitrate.Success)
        {
            parseResult.Bitrate = matchBitrate.Groups[1].Value;
        }

        // Parse Speed
        var matchSpeed = SpeedRegex.Match(line);
        if (matchSpeed.Success)
        {
            parseResult.CurrentSpeed = matchSpeed.Groups[1].Value;
        }

        return parseResult;
    }

    private EventHandler GetProcessExitHandler(Process process)
    {
        return (sender, e) =>
        {
            KillProcess(process);
        };
    }

    private void KillProcess(Process process)
    {
        try
        {
            if (process is { HasExited: false })
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to kill ffmpeg process.");
        }
    }

    /// <summary>
    /// The first audio stream's bit rate. An MP4 states it per stream; a Matroska file copied from
    /// one does not, so for an audio-only file the overall bit rate stands in (a few percent higher
    /// for the container).
    /// </summary>
    private static long? ParseAudioBitRate(List<FfprobeStream> streams, FfprobeFormat? format)
    {
        var audio = streams.FirstOrDefault(s => s.CodecType == "audio");
        if (audio is null)
        {
            return null;
        }

        if (long.TryParse(audio.BitRate, NumberStyles.None, CultureInfo.InvariantCulture, out var streamRate) && streamRate > 0)
        {
            return streamRate;
        }

        var audioOnly = streams.All(s => s.CodecType == "audio");
        return audioOnly && long.TryParse(format?.BitRate, NumberStyles.None, CultureInfo.InvariantCulture, out var formatRate) && formatRate > 0
            ? formatRate
            : null;
    }

    // Helper classes for JSON deserialization of ffprobe output
    private sealed record FfprobeOutput
    {
        [JsonPropertyName("streams")]
        public List<FfprobeStream>? Streams { get; init; } // Verwenden Sie 'init' für Unveränderlichkeit

        [JsonPropertyName("format")]
        public FfprobeFormat? Format { get; init; }
    }

    private sealed record FfprobeStream
    {
        [JsonPropertyName("width")]
        public int? Width { get; init; }

        [JsonPropertyName("height")]
        public int? Height { get; init; }

        [JsonPropertyName("duration")]
        public string? Duration { get; init; } // ffprobe outputs duration as string "HH:MM:SS.MICROSECONDS"

        [JsonPropertyName("codec_type")]
        public string? CodecType { get; init; }

        [JsonPropertyName("avg_frame_rate")]
        public string? AvgFrameRate { get; init; } // "25/1", "30000/1001", "0/0" when unknown

        [JsonPropertyName("bit_rate")]
        public string? BitRate { get; init; }
    }

    private sealed record FfprobeFormat
    {
        [JsonPropertyName("duration")]
        public string? Duration { get; init; } // Can also be in format section

        [JsonPropertyName("size")]
        public string? Size { get; init; } // Size as string

        [JsonPropertyName("start_time")]
        public string? StartTime { get; init; }

        [JsonPropertyName("bit_rate")]
        public string? BitRate { get; init; }
    }

    private sealed record ParseResult
    {
        public TimeSpan TotalDuration { get; set; }

        public TimeSpan CurrentTime { get; set; }

        public string? CurrentSpeed { get; set; }

        public string? Bitrate { get; set; }
    }
}
