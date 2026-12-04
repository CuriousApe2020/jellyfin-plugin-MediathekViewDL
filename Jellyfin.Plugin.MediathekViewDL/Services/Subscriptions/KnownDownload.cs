using MediathekView.Api.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;

/// <summary>
/// A search result this subscription has already downloaded - a candidate for a quality upgrade.
/// </summary>
/// <param name="Item">The search result.</param>
/// <param name="Path">
/// The file on disk when it was recognized by its path rather than by the download history's id or
/// URL: the broadcaster re-published the item, which gave it a new id and new URLs, but it would be
/// written to the very file this subscription wrote before. Null when the history recognized it.
/// </param>
public sealed record KnownDownload(ResultItemDto Item, string? Path);
