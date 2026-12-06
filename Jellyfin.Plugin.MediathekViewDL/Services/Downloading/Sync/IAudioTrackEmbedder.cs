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
    /// <param name="isAudioDescription">Whether the track looked for is an audio description (a German one is not the German clear-speech track).</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>True if such a track is there.</returns>
    Task<bool> ContainsTrackAsync(string videoPath, string languageCode, bool isAudioDescription, CancellationToken cancellationToken);

    /// <summary>
    /// Fills in the language of a track the plugin built in as undetermined ("und"), now that it is
    /// known - the built-in counterpart of renaming "Film.und.mka" to "Film.eng.mka".
    /// </summary>
    /// <param name="videoPath">The video.</param>
    /// <param name="languageCode">The language now known.</param>
    /// <param name="isAudioDescription">Whether the track is an audio description.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>True if such a track was there and now carries the language.</returns>
    Task<bool> RetagUndefinedAsync(string videoPath, string languageCode, bool isAudioDescription, CancellationToken cancellationToken);
}
