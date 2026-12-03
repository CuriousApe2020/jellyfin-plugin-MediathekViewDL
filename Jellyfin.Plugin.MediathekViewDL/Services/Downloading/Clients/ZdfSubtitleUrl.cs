using System;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;

/// <summary>
/// Reads the language and kind of a ZDF subtitle file from its name.
/// </summary>
/// <remarks>
/// ZDF names its subtitle files after both, e.g.
/// <c>utstreaming.zdf.de/.../F1055381_hoh_deu_James_Bond_Der_Morgen_stirbt_nie_080413.xml</c>:
/// "hoh" (hard of hearing) and "deu". Only that marker is recognized; any other file keeps being
/// downloaded as before.
/// </remarks>
public static partial class ZdfSubtitleUrl
{
    /// <summary>
    /// Recognizes a ZDF subtitle for the hard of hearing and its language.
    /// </summary>
    /// <param name="url">The subtitle URL.</param>
    /// <param name="languageCode">The three-letter language code, if recognized.</param>
    /// <returns>True if the URL is a ZDF subtitle file marked "hoh" with a language.</returns>
    public static bool TryGetHearingImpairedLanguage(string? url, out string? languageCode)
    {
        languageCode = null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || !uri.Host.EndsWith("zdf.de", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var fileName = uri.Segments[^1];
        var match = HearingImpairedMarker().Match(fileName);
        if (!match.Success)
        {
            return false;
        }

        languageCode = LanguageCodes.Normalize(match.Groups["lang"].Value);
        return languageCode is not null;
    }

    [GeneratedRegex("_hoh_(?<lang>[a-z]{3})_", RegexOptions.IgnoreCase)]
    private static partial Regex HearingImpairedMarker();
}
