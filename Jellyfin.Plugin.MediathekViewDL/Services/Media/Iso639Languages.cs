using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// The plugin's own ISO 639 table: two-letter code, three-letter code, and the German and English
/// names each language is written with in broadcaster titles.
/// </summary>
/// <remarks>
/// <para>
/// This exists because the runtime's globalization data is not something the plugin can rely on.
/// Both the code normalization and the marker vocabulary used to be derived from
/// <see cref="System.Globalization.CultureInfo"/>, which reads its data from ICU on Linux - and ICU
/// is not always there, or not always complete. On a host running with
/// <c>InvariantGlobalization</c> (or a trimmed container image), every one of those lookups fails
/// silently rather than throwing:
/// </para>
/// <list type="bullet">
/// <item><description>
/// <c>new CultureInfo("en").ThreeLetterISOLanguageName</c> stops resolving, so "en" normalizes to
/// nothing - which made a plain German track ("de") test as <em>undetermined</em> and behave like an
/// unresolved original version.
/// </description></item>
/// <item><description>
/// The German language names disappear, so "(Französisch)" and "(Niederländisch)" - the markers the
/// German broadcasters actually use - go unrecognized, and every foreign-language item silently
/// counts as German.
/// </description></item>
/// </list>
/// <para>
/// Shipping the table means those answers are the same on every host. The culture data is still
/// consulted afterwards, purely to add names this table does not list (native spellings such as
/// "français", and languages beyond the set below), so nothing that is recognized today stops
/// being recognized.
/// </para>
/// <para>
/// The three-letter codes are ISO 639-2/T, matching .NET's <c>ThreeLetterISOLanguageName</c> and
/// therefore the codes already written into file names and Matroska tags: "deu" not "ger", "fra"
/// not "fre", "nld" not "dut", "ces" not "cze", "ell" not "gre", "fas" not "per", "ron" not "rum",
/// "slk" not "slo", "sqi" not "alb", "hye" not "arm", "kat" not "geo", "mkd" not "mac", "isl" not
/// "ice", "zho" not "chi", "eus" not "baq", "cym" not "wel".
/// </para>
/// </remarks>
public static class Iso639Languages
{
    private static readonly Iso639LanguageEntry[] EntryTable =
    [
        new("de", "deu", ["Deutsch", "German"]),
        new("en", "eng", ["Englisch", "English"]),
        new("fr", "fra", ["Französisch", "Franzoesisch", "French"]),
        new("es", "spa", ["Spanisch", "Spanish"]),
        new("it", "ita", ["Italienisch", "Italian"]),
        new("pl", "pol", ["Polnisch", "Polish"]),
        new("nl", "nld", ["Niederländisch", "Niederlaendisch", "Holländisch", "Dutch"]),
        new("pt", "por", ["Portugiesisch", "Portuguese"]),
        new("ru", "rus", ["Russisch", "Russian"]),
        new("tr", "tur", ["Türkisch", "Tuerkisch", "Turkish"]),
        new("ar", "ara", ["Arabisch", "Arabic"]),
        new("uk", "ukr", ["Ukrainisch", "Ukrainian"]),
        new("el", "ell", ["Griechisch", "Greek"]),
        new("sv", "swe", ["Schwedisch", "Swedish"]),
        new("da", "dan", ["Dänisch", "Daenisch", "Danish"]),
        new("no", "nor", ["Norwegisch", "Norwegian"]),
        new("nb", "nob", ["Bokmål", "Norwegian Bokmål"]),
        new("nn", "nno", ["Nynorsk", "Norwegian Nynorsk"]),
        new("fi", "fin", ["Finnisch", "Finnish"]),
        new("cs", "ces", ["Tschechisch", "Czech"]),
        new("hu", "hun", ["Ungarisch", "Hungarian"]),
        new("ro", "ron", ["Rumänisch", "Rumaenisch", "Romanian"]),
        new("ja", "jpn", ["Japanisch", "Japanese"]),
        new("zh", "zho", ["Chinesisch", "Chinese"]),
        new("ko", "kor", ["Koreanisch", "Korean"]),
        new("he", "heb", ["Hebräisch", "Hebraeisch", "Hebrew"]),
        new("hi", "hin", ["Hindi"]),
        new("fa", "fas", ["Persisch", "Farsi", "Persian"]),
        new("hr", "hrv", ["Kroatisch", "Croatian"]),
        new("sr", "srp", ["Serbisch", "Serbian"]),
        new("bs", "bos", ["Bosnisch", "Bosnian"]),
        new("sl", "slv", ["Slowenisch", "Slovenian"]),
        new("sk", "slk", ["Slowakisch", "Slovak"]),
        new("bg", "bul", ["Bulgarisch", "Bulgarian"]),
        new("ca", "cat", ["Katalanisch", "Catalan"]),
        new("is", "isl", ["Isländisch", "Islaendisch", "Icelandic"]),
        new("lt", "lit", ["Litauisch", "Lithuanian"]),
        new("lv", "lav", ["Lettisch", "Latvian"]),
        new("et", "est", ["Estnisch", "Estonian"]),
        new("ga", "gle", ["Irisch", "Irish"]),
        new("cy", "cym", ["Walisisch", "Welsh"]),
        new("sq", "sqi", ["Albanisch", "Albanian"]),
        new("mk", "mkd", ["Mazedonisch", "Macedonian"]),
        new("hy", "hye", ["Armenisch", "Armenian"]),
        new("ka", "kat", ["Georgisch", "Georgian"]),
        new("th", "tha", ["Thailändisch", "Thailaendisch", "Thai"]),
        new("vi", "vie", ["Vietnamesisch", "Vietnamese"]),
        new("id", "ind", ["Indonesisch", "Indonesian"]),
        new("ms", "msa", ["Malaiisch", "Malay"]),
        new("af", "afr", ["Afrikaans"]),
        new("sw", "swa", ["Suaheli", "Swahili"]),
        new("la", "lat", ["Latein", "Latin"]),
        new("yi", "yid", ["Jiddisch", "Yiddish"]),
        new("rm", "roh", ["Rätoromanisch", "Raetoromanisch", "Romansh"]),
        new("lb", "ltz", ["Luxemburgisch", "Luxembourgish"]),
        new("eu", "eus", ["Baskisch", "Basque"]),
        new("gl", "glg", ["Galicisch", "Galician"]),
    ];

    private static readonly Dictionary<string, string> TwoToThreeLetter = BuildTwoToThreeLetter();

    /// <summary>
    /// Gets the table's entries.
    /// </summary>
    public static IReadOnlyList<Iso639LanguageEntry> Entries { get; } = new ReadOnlyCollection<Iso639LanguageEntry>(EntryTable);

    /// <summary>
    /// Translates a two-letter ISO 639-1 code into its three-letter ISO 639-2/T form, without
    /// consulting the runtime's globalization data.
    /// </summary>
    /// <param name="twoLetterCode">The two-letter code, e.g. "en".</param>
    /// <returns>The three-letter code, or null when the table does not list that language.</returns>
    public static string? ToThreeLetter(string twoLetterCode)
    {
        if (string.IsNullOrWhiteSpace(twoLetterCode))
        {
            return null;
        }

        return TwoToThreeLetter.TryGetValue(twoLetterCode, out var threeLetter) ? threeLetter : null;
    }

    private static Dictionary<string, string> BuildTwoToThreeLetter()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in EntryTable)
        {
            map[entry.TwoLetterCode] = entry.ThreeLetterCode;
        }

        return map;
    }
}
