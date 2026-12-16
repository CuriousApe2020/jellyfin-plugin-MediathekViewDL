using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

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
public sealed class OriginalVersionLanguageCache : IDisposable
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

    // Written at most this often while lookups come in; the rest on shutdown.
    private static readonly TimeSpan _saveInterval = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly TimeProvider _timeProvider;
    private readonly string? _storePath;
    private readonly object _saveLock = new();
    private DateTimeOffset _lastSave = DateTimeOffset.MinValue;
    private bool _dirty;

    /// <summary>
    /// Initializes a new instance of the <see cref="OriginalVersionLanguageCache"/> class.
    /// </summary>
    /// <param name="timeProvider">The clock.</param>
    /// <param name="storePath">
    /// A file to keep the answers in across restarts of Jellyfin, or null to keep them in memory only.
    /// Without it every restart (and every plugin update) asked the broadcasters again for every
    /// original version of every subscription - several hundred requests in one run.
    /// </param>
    public OriginalVersionLanguageCache(TimeProvider timeProvider, string? storePath = null)
    {
        _timeProvider = timeProvider;
        _storePath = storePath;
        Load();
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
        lock (_saveLock)
        {
            _dirty = true;
        }

        if (_timeProvider.GetUtcNow() - _lastSave >= _saveInterval)
        {
            Save();
        }
    }

    /// <summary>
    /// Writes answers not stored yet to the file.
    /// </summary>
    public void Save()
    {
        if (_storePath is null)
        {
            return;
        }

        lock (_saveLock)
        {
            if (!_dirty)
            {
                return;
            }

            try
            {
                var now = _timeProvider.GetUtcNow();
                var stored = _entries
                    .Where(e => e.Value.ExpiresAt > now)
                    .ToDictionary(e => e.Key, e => new StoredEntry(e.Value.Lookup.Outcome, e.Value.Lookup.Language, e.Value.ExpiresAt), StringComparer.Ordinal);
                var directory = Path.GetDirectoryName(_storePath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                // Written beside the file and moved into place: a crash mid-write leaves the old file.
                var temporary = _storePath + ".mvdl-tmp";
                File.WriteAllText(temporary, JsonSerializer.Serialize(stored));
                File.Move(temporary, _storePath, overwrite: true);
                _dirty = false;
                _lastSave = now;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Only a cache: the answers are asked for again after the next restart.
                _lastSave = _timeProvider.GetUtcNow();
            }
        }
    }

    /// <inheritdoc />
    public void Dispose() => Save();

    private void Load()
    {
        if (_storePath is null || !File.Exists(_storePath))
        {
            return;
        }

        try
        {
            var stored = JsonSerializer.Deserialize<Dictionary<string, StoredEntry>>(File.ReadAllText(_storePath));
            var now = _timeProvider.GetUtcNow();
            foreach (var (key, entry) in stored ?? [])
            {
                if (entry.ExpiresAt > now && GetLifetime(entry.Outcome) is not null)
                {
                    _entries[key] = new Entry(new OriginalVersionLanguageLookup(entry.Outcome, entry.Language), entry.ExpiresAt);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // A damaged or unreadable file: start empty, it is rewritten with the next answers.
        }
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

    private sealed record StoredEntry(OriginalVersionLanguageOutcome Outcome, string? Language, DateTimeOffset ExpiresAt);
}
