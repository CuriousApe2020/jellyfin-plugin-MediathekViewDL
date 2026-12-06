using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Helpers;

/// <summary>
/// Serialises the rewriting of one video file across jobs running in parallel.
/// </summary>
/// <remarks>
/// Building a track in, a quality upgrade and a track check all read the video, write a new one and
/// swap it in. With more than one parallel download two of them can meet on the same film (a check
/// queued in one run, an upgrade in the next); without this the second would read the file the first
/// is replacing, and one result would be lost.
/// </remarks>
public static class VideoFileLock
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);

    /// <summary>
    /// Waits until no other job rewrites <paramref name="videoPath"/>, then holds it until disposed.
    /// </summary>
    /// <param name="videoPath">The video.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The hold; dispose it to let others in.</returns>
    public static async Task<IDisposable> AcquireAsync(string videoPath, CancellationToken cancellationToken)
    {
        var semaphore = _locks.GetOrAdd(Path.GetFullPath(videoPath), _ => new SemaphoreSlim(1, 1));
        await semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new Hold(semaphore);
    }

    private sealed class Hold : IDisposable
    {
        private SemaphoreSlim? _semaphore;

        public Hold(SemaphoreSlim semaphore)
        {
            _semaphore = semaphore;
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref _semaphore, null)?.Release();
        }
    }
}
