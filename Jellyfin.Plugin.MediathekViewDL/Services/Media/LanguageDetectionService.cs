using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <summary>
/// A service to detect a language from a string based on various language identifiers.
/// This service pre-compiles regex patterns for performance.
/// </summary>
public class LanguageDetectionService : ILanguageDetectionService
{
    private readonly List<LanguageData> _languageDataList;
    private readonly HashSet<string> _ovIdentifiers = new(StringComparer.OrdinalIgnoreCase)
    {
        "OV", "OmU", "OmeU", "Originalversion", "Originalversion mit Untertitel"
    };

    private readonly Regex _parenthesesRegex;

    /// <summary>
    /// Initializes a new instance of the <see cref="LanguageDetectionService"/> class.
    /// </summary>
    public LanguageDetectionService()
    {
        var parenthesesPattern = @"\((?<content>[^)]*)\)";
        _parenthesesRegex = new Regex(parenthesesPattern, RegexOptions.Compiled);

        // 2. Seed the vocabulary from the plugin's own table, then let the runtime's culture data
        // add whatever else it knows.
        //
        // The table has to come first because the culture data is not dependable: it reads from ICU
        // on Linux, and on a host running invariant globalization - or a container image with ICU
        // stripped out - the German display names simply are not there. Detection then failed to
        // recognize "(Französisch)" and "(Niederländisch)", the very markers the German
        // broadcasters use, and every foreign-language item quietly counted as German. Seeding from
        // the table makes the answer the same on every host; the cultures below still contribute
        // native spellings ("français") and languages the table does not list, so nothing that is
        // recognized today stops being recognized.
        _languageDataList = new List<LanguageData>();
        var byThreeLetterCode = new Dictionary<string, LanguageData>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in Iso639Languages.Entries)
        {
            var data = new LanguageData
            {
                ThreeLetterIsoName = entry.ThreeLetterCode,
                TwoLetterISOLanguageName = entry.TwoLetterCode,
                LanguageNames = new HashSet<string>(entry.Names, StringComparer.OrdinalIgnoreCase),
            };

            _languageDataList.Add(data);
            byThreeLetterCode[entry.ThreeLetterCode] = data;
        }

        var originalUiCulture = Thread.CurrentThread.CurrentUICulture;
        try
        {
            Thread.CurrentThread.CurrentUICulture = new CultureInfo("de-DE");
            var neutralCultures = CultureInfo.GetCultures(CultureTypes.NeutralCultures);

            foreach (var culture in neutralCultures)
            {
                if (string.IsNullOrEmpty(culture.Name) || culture.ThreeLetterISOLanguageName == "ivl")
                {
                    continue;
                }

                var identifiers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    culture.EnglishName, culture.DisplayName, culture.NativeName
                };
                identifiers.RemoveWhere(string.IsNullOrWhiteSpace);
                if (identifiers.Count == 0)
                {
                    continue;
                }

                // A language the table already covers keeps its table entry and only gains the
                // extra spellings, so the shipped three-letter code stays authoritative.
                if (byThreeLetterCode.TryGetValue(culture.ThreeLetterISOLanguageName, out var existing))
                {
                    existing.LanguageNames.UnionWith(identifiers);
                    continue;
                }

                var added = new LanguageData
                {
                    ThreeLetterIsoName = culture.ThreeLetterISOLanguageName,
                    TwoLetterISOLanguageName = culture.TwoLetterISOLanguageName,
                    LanguageNames = identifiers,
                };

                _languageDataList.Add(added);
                byThreeLetterCode[culture.ThreeLetterISOLanguageName] = added;
            }
        }
        catch (CultureNotFoundException)
        {
            // No usable culture data on this host - the table above already covers the languages
            // that actually appear in broadcaster titles, so detection carries on with it alone.
        }
        finally
        {
            Thread.CurrentThread.CurrentUICulture = originalUiCulture;
        }
    }

    /// <summary>
    /// Detects the language from a given title string.
    /// </summary>
    /// <param name="title">The title string to analyze.</param>
    /// <returns>
    /// A <see cref="LanguageDetectionResult"/> saying what the title told us and carrying the
    /// cleaned title. This reports a finding rather than a language code: deciding what to do when
    /// the title names nothing, or announces an original version without naming its language, is
    /// the caller's business, not the detector's. Use
    /// <see cref="LanguageDetectionResult.Resolve"/> for the plain default-applying behaviour.
    /// </returns>
    public virtual LanguageDetectionResult DetectLanguage(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return NotFound(title ?? string.Empty);
        }

        var matches = _parenthesesRegex.Matches(title);
        foreach (Match match in matches)
        {
            string content = match.Groups["content"].Value.Trim();
            // If any parentheses content is empty, return default.
            if (string.IsNullOrWhiteSpace(content))
            {
                continue;
            }

            if (_ovIdentifiers.Contains(content))
            {
                // An original-version marker is a finding in its own right, not a missing value:
                // the title states that this is *not* the channel's default language, without
                // saying what it is instead. Callers can look that up (see the broadcaster
                // resolvers) or apply their configured policy; either way they need to know the
                // marker was there, which reporting it as a bare "und" code used to hide.
                return new LanguageDetectionResult
                {
                    Finding = LanguageFinding.OriginalVersionUnnamed,
                    MatchedIdentifier = content,
                    CleanedTitle = GetCleandRegexMatch(title, match)
                };
            }
            else if (_languageDataList.Any(ld => ld.LanguageNames.Contains(content)))
            {
                var langData = _languageDataList.First(ld => ld.LanguageNames.Contains(content));

                return Named(langData.ThreeLetterIsoName, content, GetCleandRegexMatch(title, match))
                    ?? NotFound(title);
            }
        }

        // Second pass, run only after every parenthesis has been offered a real language *name*:
        // some broadcasters put the bare ISO code there instead. ZDF marks the Dutch original
        // version of "Blind Sherlock" as "(nld)", which matched nothing above - so the episode kept
        // the marker in its title, counted as the ordinary German version and was fetched a second
        // time as a full video instead of landing as an audio track next to the German one.
        //
        // Only the three-letter code is accepted. Two-letter codes are short enough to collide with
        // ordinary parenthetical text - "is", "it", "no" and "so" are all languages - and nothing
        // seen in the wild uses them. Three-letter codes are not risk-free either (Tongan is "ton",
        // Manx is "man"), but a bare three-letter word in parentheses is rare enough, and running
        // this only after the name pass means a real language name anywhere in the title wins.
        foreach (Match match in matches)
        {
            string content = match.Groups["content"].Value.Trim();
            if (content.Length != 3)
            {
                continue;
            }

            var byCode = _languageDataList.Find(ld => ld.ThreeLetterIsoName.Equals(content, StringComparison.OrdinalIgnoreCase));
            if (byCode != null)
            {
                return Named(byCode.ThreeLetterIsoName, content, GetCleandRegexMatch(title, match))
                    ?? NotFound(title);
            }
        }

        // Next, check for a language extension in the filename (if its an filename).
        //
        // Both the two- and three-letter forms are accepted here, because this reads names that
        // already exist on disk: a sidecar may have been written by an older version of the plugin,
        // by another tool, or by hand, and Jellyfin's own convention is the two-letter one. The
        // code is normalized on the way out, so "Show.en.mka" reports "eng" - the same value the
        // download side derives from the API. Reporting the raw segment instead is what used to
        // make the two sides disagree, so an existing English track looked missing and was fetched
        // again on every run.
        string langExtension = GetLanguageExtension(title);
        if (!string.IsNullOrEmpty(langExtension) && _languageDataList.Any(id => id.TwoLetterISOLanguageName.Equals(langExtension, StringComparison.OrdinalIgnoreCase) ||
                                           id.ThreeLetterIsoName.Equals(langExtension, StringComparison.OrdinalIgnoreCase)))
        {
            var named = Named(langExtension, langExtension, GetCleanedLanguageExtensionTitle(title, langExtension));
            if (named is not null)
            {
                return named;
            }
        }

        return NotFound(title);
    }

    /// <summary>
    /// Builds a <see cref="LanguageFinding.Named"/> result, normalizing the code into the plugin's
    /// three-letter form. Returns null when the value names no language after normalization, so
    /// callers fall through to the remaining detection steps instead of emitting a code the rest
    /// of the plugin cannot match.
    /// </summary>
    private static LanguageDetectionResult? Named(string languageCode, string matchedIdentifier, string cleanedTitle)
    {
        var normalized = LanguageCodes.Normalize(languageCode);
        if (normalized is null)
        {
            return null;
        }

        return new LanguageDetectionResult
        {
            Finding = LanguageFinding.Named,
            LanguageCode = normalized,
            MatchedIdentifier = matchedIdentifier,
            CleanedTitle = cleanedTitle
        };
    }

    /// <summary>
    /// Builds a result for a title that carried no language information at all.
    /// </summary>
    private static LanguageDetectionResult NotFound(string title)
        => new() { Finding = LanguageFinding.NotFound, CleanedTitle = title };

    /// <summary>
    /// Extracts a potential language extension from the title.
    /// This method does assume that the language extension is the second last dot-separated segment in the filename.
    /// </summary>
    /// <param name="title">The title string to analyze.</param>
    /// <returns>Returns the language extension if found; otherwise, an empty string.</returns>
    private string GetLanguageExtension(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        var filename = Path.GetFileName(title);
        ReadOnlySpan<char> span = filename.AsSpan();

        int lastDot = span.LastIndexOf('.');
        if (lastDot <= 0 || (filename.Length - lastDot - 1) > 5) // 0 = leading dot (".hidden") or no dot, or extension too long
        {
            return string.Empty;
        }

        int prevDot = span.Slice(0, lastDot).LastIndexOf('.');
        if (prevDot < 0 || (lastDot - prevDot - 1) is > 3 or < 2) // no previous dot or segment too long, lang codes are 2 or 3 letters
        {
            return string.Empty;
        }

        var langSpan = span.Slice(prevDot + 1, lastDot - prevDot - 1);
        return langSpan.ToString(); // nur hier wird ein string alloziert
    }

    /// <summary>
    /// Cleans the title by removing the specified language extension segment.
    /// </summary>
    /// <param name="title">The original title string.</param>
    /// <param name="langExtension">The language extension segment to remove.</param>
    /// <returns>The cleaned title string with the language extension removed.</returns>
    private string GetCleanedLanguageExtensionTitle(string title, string langExtension)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(langExtension))
        {
            return title;
        }

        var filename = Path.GetFileName(title);
        ReadOnlySpan<char> span = filename.AsSpan();

        int lastDot = span.LastIndexOf('.');
        if (lastDot <= 0) // 0 = leading dot (".hidden") or no dot
        {
            return title;
        }

        int prevDot = span.Slice(0, lastDot).LastIndexOf('.');
        if (prevDot < 0)
        {
            return title;
        }

        var langSpan = span.Slice(prevDot + 1, lastDot - prevDot - 1);
        if (!langSpan.Equals(langExtension, StringComparison.OrdinalIgnoreCase))
        {
            return title;
        }

        // Build cleaned title by removing the language extension segment.
        string cleanedTitle = string.Concat(span.Slice(0, prevDot), span.Slice(lastDot));
        return cleanedTitle.ToString();
    }

    private string GetCleandRegexMatch(string title, Match match)
    {
        var start = title.Substring(0, match.Index);
        var end = title.Substring(match.Index + match.Length);
        string cleanedTitle = start + end;
        cleanedTitle = Regex.Replace(cleanedTitle, @"\s{2,}", " ").Trim(); // Collapse spaces.
        return cleanedTitle;
    }

    /// <summary>
    /// Holds data for a single language to aid in detection.
    /// </summary>
    private sealed class LanguageData
    {
        public required string ThreeLetterIsoName { get; init; }

        public required string TwoLetterISOLanguageName { get; init; }

        public required HashSet<string> LanguageNames { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    }
}
