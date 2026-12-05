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
}
