using System;
using System.Collections.ObjectModel;
using System.Xml.Serialization;

namespace Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration.SubscriptionSettings;

/// <summary>
/// Base settings for searching the Mediathek.
/// </summary>
/// <remarks>
/// <see cref="XmlTypeAttribute"/> is set explicitly to avoid an XmlSerializer type-mapping
/// collision with the upstream plugin's identically-named type when both are loaded side by
/// side - see the remarks on <see cref="PluginConfiguration"/> for the full explanation.
/// </remarks>
[XmlType(TypeName = "MediathekViewDLForkBaseSearchSettings")]
public record BaseSearchSettings
{
    /// <summary>
    /// Gets the minimum duration in minutes for search results.
    /// </summary>
    public int? MinDurationMinutes { get; init; }

    /// <summary>
    /// Gets the maximum duration in minutes for search results.
    /// </summary>
    public int? MaxDurationMinutes { get; init; }

    /// <summary>
    /// Gets the minimum broadcast date for search results.
    /// </summary>
    public DateTimeOffset? MinBroadcastDate { get; init; }

    /// <summary>
    /// Gets the maximum broadcast date for search results.
    /// </summary>
    public DateTimeOffset? MaxBroadcastDate { get; init; }

    /// <summary>
    /// Gets a value indicating whether broadcasts on Saturday or Sunday (German local time) are
    /// skipped - for daily shows whose weekend airings are repeats of weekday episodes. Kept for
    /// subscriptions saved before <see cref="BroadcastWeekdays"/> existed; the editor turns it into
    /// Monday to Friday.
    /// </summary>
    public bool SkipWeekendBroadcasts { get; init; }

    /// <summary>
    /// Gets the weekdays (German local time) whose broadcasts are downloaded, e.g. Monday to Friday
    /// for a daily show whose weekend airings are repeats. Empty or null: every day.
    /// </summary>
    public Collection<DayOfWeek> BroadcastWeekdays { get; init; } = new();
}
