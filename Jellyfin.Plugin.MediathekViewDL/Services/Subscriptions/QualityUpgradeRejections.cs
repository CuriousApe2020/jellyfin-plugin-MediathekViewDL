using System;
using System.Collections.Concurrent;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;

/// <summary>
/// Remembers upgrades that were checked and turned down, so a subscription run every few hours does
/// not probe the same files again each time.
/// </summary>
/// <remarks>
/// A version that is not reachable may come back soon (that is how a low quality got downloaded in
/// the first place), so that is asked again after a day. A version that is reachable but differs in
/// length or is not sharper rarely changes - but broadcasters do re-publish films and swap files, so
/// that answer holds for a week, not longer. Kept in memory only:
/// a restart simply checks once more.
/// </remarks>
public sealed class QualityUpgradeRejections
{
    /// <summary>How long an unreachable better version is left alone.</summary>
    public static readonly TimeSpan UnreachableLifetime = TimeSpan.FromDays(1);

    /// <summary>How long a better version with another length or no higher resolution is left alone.</summary>
    public static readonly TimeSpan MismatchLifetime = TimeSpan.FromDays(7);

    private readonly ConcurrentDictionary<string, DateTimeOffset> _until = new(StringComparer.Ordinal);
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="QualityUpgradeRejections"/> class.
    /// </summary>
    /// <param name="timeProvider">The clock.</param>
    public QualityUpgradeRejections(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Checks whether upgrading <paramref name="itemId"/> was turned down recently.
    /// </summary>
    /// <param name="itemId">The item id.</param>
    /// <returns>True while the rejection holds.</returns>
    public bool IsRejected(string itemId)
    {
        var key = itemId;
        if (!_until.TryGetValue(key, out var until))
        {
            return false;
        }

        if (until > _timeProvider.GetUtcNow())
        {
            return true;
        }

        _until.TryRemove(key, out _);
        return false;
    }

    /// <summary>
    /// Remembers that upgrading <paramref name="itemId"/> was turned down.
    /// </summary>
    /// <param name="itemId">The item id.</param>
    /// <param name="lifetime">How long to leave it alone.</param>
    public void Reject(string itemId, TimeSpan lifetime)
    {
        _until[itemId] = _timeProvider.GetUtcNow() + lifetime;
    }
}
