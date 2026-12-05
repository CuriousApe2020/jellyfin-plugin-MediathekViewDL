using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Sync;

/// <summary>
/// Builds the audio of another language version into a video, moved by the measured offset.
/// </summary>
public interface IAudioTrackEmbedder
{
    /// <summary>
    /// Writes <see cref="EmbedAudioRequest.VideoPath"/> with the audio of
    /// <see cref="EmbedAudioRequest.SourcePath"/> added to <see cref="EmbedAudioRequest.OutputPath"/>.
    /// </summary>
    /// <param name="request">What to build in where.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>True when the output was written.</returns>
    Task<bool> EmbedAsync(EmbedAudioRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Checks whether the plugin already built a track of the given language into the video.
    /// </summary>
    /// <param name="videoPath">The video.</param>
    /// <param name="languageCode">The language (ISO 639-2).</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>True if such a track is there.</returns>
    Task<bool> ContainsTrackAsync(string videoPath, string languageCode, CancellationToken cancellationToken);
}
