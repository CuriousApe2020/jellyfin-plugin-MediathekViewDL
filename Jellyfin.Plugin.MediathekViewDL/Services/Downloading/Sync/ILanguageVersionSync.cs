using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Sync;

/// <summary>
/// Measures how a language version of a film is shifted against the video it is to be added to.
/// </summary>
public interface ILanguageVersionSync
{
    /// <summary>
    /// Compares the picture of <paramref name="otherPath"/> with that of <paramref name="referencePath"/>.
    /// </summary>
    /// <param name="referencePath">The video the audio is to be added to (file or URL).</param>
    /// <param name="otherPath">The language version whose audio is to be added (file or URL).</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>How the two relate in time.</returns>
    Task<SyncVerdict> MeasureAsync(string referencePath, string otherPath, CancellationToken cancellationToken);

    /// <summary>
    /// Compares the picture of <paramref name="otherPath"/> with that of <paramref name="referencePath"/>
    /// using checkpoints of the given length (shorter when the other version is read over the network).
    /// </summary>
    /// <param name="referencePath">The video the audio is to be added to (file or URL).</param>
    /// <param name="otherPath">The language version whose audio is to be added (file or URL).</param>
    /// <param name="window">Length of a checkpoint in seconds.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>How the two relate in time.</returns>
    Task<SyncVerdict> MeasureAsync(string referencePath, string otherPath, double window, CancellationToken cancellationToken);
}
