using System;
using System.Collections.Concurrent;
using System.Linq;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// Remembers broadcaster answers about original-version languages for the lifetime of the server,
/// so that the same item is not looked up again on every subscription run.
/// </summary>
/// <remarks>
/// How long an answer is kept depends on how likely it is to change:
/// a named language does not change, an entry the broadcaster took down stays down, and an answer
/// without a language is kept for a day only, because a freshly published entry may get its audio
/// data later. Failed lookups are never kept - they are retried on the next run.
/// </remarks>
public sealed class OriginalVersionLanguageCache
{
    /// <summary>
    /// How long a named language is kept.
    /// </summary>
    public static readonly TimeSpan FoundLifetime = TimeSpan.FromDays(30);

    /// <summary>
    /// How long the knowledge that the broadcaster took an entry down is kept.
    /// </summary>
    public static readonly TimeSpan GoneLifetime = TimeSpan.FromDays(7);

    /// <summary>
    /// How long an answer without a language is kept.
    /// </summary>
    public static readonly TimeSpan NotNamedLifetime = TimeSpan.FromDays(1);

    // A day's runs touch a few hundred items; this only stops the dictionary from growing without
    // bound on a server that runs for months with many subscriptions.
    private const int PruneThreshold = 20_000;

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="OriginalVersionLanguageCache"/> class.
    /// </summary>
    /// <param name="timeProvider">The clock used to expire entries.</param>
    public OriginalVersionLanguageCache(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Gets the number of entries currently held, including expired ones not yet pruned.
    /// </summary>
    public int Count => _entries.Count;

    /// <summary>
    /// Looks up a remembered answer for the given item URL.
    /// </summary>
    /// <param name="itemWebsiteUrl">The item's broadcaster page URL.</param>
    /// <param name="lookup">The remembered answer, if one is still valid.</param>
    /// <returns>True if a still-valid answer was found.</returns>
    public bool TryGet(string itemWebsiteUrl, out OriginalVersionLanguageLookup lookup)
    {
        if (_entries.TryGetValue(itemWebsiteUrl, out var entry))
        {
            if (entry.ExpiresAt > _timeProvider.GetUtcNow())
            {
                lookup = entry.Lookup;
                return true;
            }

            _entries.TryRemove(itemWebsiteUrl, out _);
        }

        lookup = OriginalVersionLanguageLookup.Unavailable;
        return false;
    }

    /// <summary>
    /// Remembers an answer for the given item URL, unless it is one that should be asked again.
    /// </summary>
    /// <param name="itemWebsiteUrl">The item's broadcaster page URL.</param>
    /// <param name="lookup">The answer the broadcaster gave.</param>
    public void Remember(string itemWebsiteUrl, OriginalVersionLanguageLookup lookup)
    {
        ArgumentNullException.ThrowIfNull(lookup);

        var lifetime = GetLifetime(lookup.Outcome);
        if (lifetime is null)
        {
            return;
        }

        if (_entries.Count >= PruneThreshold)
        {
            PruneExpired();
        }

        _entries[itemWebsiteUrl] = new Entry(lookup, _timeProvider.GetUtcNow() + lifetime.Value);
    }

    private static TimeSpan? GetLifetime(OriginalVersionLanguageOutcome outcome) => outcome switch
    {
        OriginalVersionLanguageOutcome.Found => FoundLifetime,
        OriginalVersionLanguageOutcome.Gone => GoneLifetime,
        OriginalVersionLanguageOutcome.NotNamed => NotNamedLifetime,
        _ => null,
    };

    private void PruneExpired()
    {
        var now = _timeProvider.GetUtcNow();
        foreach (var expired in _entries.Where(e => e.Value.ExpiresAt <= now).Select(e => e.Key).ToList())
        {
            _entries.TryRemove(expired, out _);
        }

        // Every entry still valid: start over rather than grow further. The cost is one more
        // lookup per item, which is what every run paid before this cache existed.
        if (_entries.Count >= PruneThreshold)
        {
            _entries.Clear();
        }
    }

    private sealed record Entry(OriginalVersionLanguageLookup Lookup, DateTimeOffset ExpiresAt);
}
