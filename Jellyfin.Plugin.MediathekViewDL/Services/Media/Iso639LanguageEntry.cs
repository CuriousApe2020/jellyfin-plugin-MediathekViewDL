using System.Collections.Generic;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// One language in <see cref="Iso639Languages"/>: its ISO codes and the names it is written with in
/// broadcaster titles.
/// </summary>
/// <param name="TwoLetterCode">The ISO 639-1 code, e.g. "fr".</param>
/// <param name="ThreeLetterCode">The ISO 639-2/T code, e.g. "fra".</param>
/// <param name="Names">
/// The names this language appears under. German first, since that is what the broadcasters write,
/// with an unaccented spelling where a title might carry one and the English name for the
/// occasional English-language listing.
/// </param>
public sealed record Iso639LanguageEntry(string TwoLetterCode, string ThreeLetterCode, IReadOnlyList<string> Names);
