using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class LanguageDetectionServiceTests
{
    private readonly LanguageDetectionService _service;

    public LanguageDetectionServiceTests()
    {
        _service = new LanguageDetectionService();
    }

    [Theory]
    // Standard Titles (No explicit language)
    [InlineData("Folge 168: Lehrer sind auch nur Menschen (S11/E04)", "deu", "Folge 168: Lehrer sind auch nur Menschen (S11/E04)")]
    [InlineData("Folge 178: Im Auftrag des Teufels (S12/E02)", "deu", "Folge 178: Im Auftrag des Teufels (S12/E02)")]
    [InlineData("Magie außer Kontrolle (S02/E18)", "deu", "Magie außer Kontrolle (S02/E18)")]
    [InlineData("Wo ist er? (S02/E06)", "deu", "Wo ist er? (S02/E06)")]
    [InlineData("Folge 6: Die Bande (S02/E06)", "deu", "Folge 6: Die Bande (S02/E06)")]
    [InlineData("Folge 5: Die Lawine (S02/E05)", "deu", "Folge 5: Die Lawine (S02/E05)")]
    [InlineData("Heinz (S01/E08)", "deu", "Heinz (S01/E08)")]
    [InlineData("Durrieux (S01/E07)", "deu", "Durrieux (S01/E07)")]
    [InlineData("Prudence (S01/E06)", "deu", "Prudence (S01/E06)")]
    [InlineData("Gwen (S01/E05)", "deu", "Gwen (S01/E05)")]
    [InlineData("Quentin (S01/E04)", "deu", "Quentin (S01/E04)")]

    // Explicit Language
    [InlineData("Am Limit (S02/E03) (Englisch)", "eng", "Am Limit (S02/E03)")]
    [InlineData("Heinz (S01/E08) (Französisch)", "fra", "Heinz (S01/E08)")]
    [InlineData("Durrieux (S01/E07) (Französisch)", "fra", "Durrieux (S01/E07)")]
    [InlineData("Prudence (S01/E06) (Französisch)", "fra", "Prudence (S01/E06)")]
    [InlineData("Gwen (S01/E05) (Französisch)", "fra", "Gwen (S01/E05)")]
    [InlineData("Quentin (S01/E04) (Französisch)", "fra", "Quentin (S01/E04)")]
    [InlineData("S02E14 - Opfer.eng.strm", "eng", "S02E14 - Opfer.strm")]
    [InlineData("S02E04 - Krieger und Hüter.eng.strm", "eng", "S02E04 - Krieger und Hüter.strm")]


    // Absolute Numbering (No explicit language)
    [InlineData("Nix für die Katz · 13.06.13 | Folge 1135", "deu", "Nix für die Katz · 13.06.13 | Folge 1135")]
    [InlineData("98. Gefangene von Avalon", "deu", "98. Gefangene von Avalon")]
    [InlineData("94. Iwein der Schreckliche", "deu", "94. Iwein der Schreckliche")]
    [InlineData("3. Anziehungskräfte", "deu", "3. Anziehungskräfte")]
    [InlineData("Folge 52: Akte Waschbär", "deu", "Folge 52: Akte Waschbär")]

    // Feature Tags (keep only 5)
    [InlineData("Alles im Einklang (157) - Audiodeskription", "deu", "Alles im Einklang (157) - Audiodeskription")]
    [InlineData("Der Erlkönig (152) - Audiodeskription", "deu", "Der Erlkönig (152) - Audiodeskription")]
    [InlineData("Gnadenbrot (253) (Audiodeskription)", "deu", "Gnadenbrot (253) (Audiodeskription)")]
    [InlineData("Magie außer Kontrolle (S02/E18) (Audiodeskription)", "deu", "Magie außer Kontrolle (S02/E18) (Audiodeskription)")]
    [InlineData("Wo ist er? (S02/E06) (Audiodeskription)", "deu", "Wo ist er? (S02/E06) (Audiodeskription)")]
    [InlineData("Folge 6: Die Bande (S02/E06) (Audiodeskription)", "deu", "Folge 6: Die Bande (S02/E06) (Audiodeskription)")]

    // Titles without numbers or features
    [InlineData("Folge 5: Die Lawine (S02/E05) (Audiodeskription)", "deu", "Folge 5: Die Lawine (S02/E05) (Audiodeskription)")]
    [InlineData("Arrietty und die wundersame Welt der Borger", "deu", "Arrietty und die wundersame Welt der Borger")]
    [InlineData("u.a. Deutschlandtag der Jungen Union (JU) mit Friedrich Merz (CDU, Bundeskanzler)", "deu", "u.a. Deutschlandtag der Jungen Union (JU) mit Friedrich Merz (CDU, Bundeskanzler)")]
    [InlineData("Gartenreise: Vielfältige Gartenkunst in Dänemark", "deu", "Gartenreise: Vielfältige Gartenkunst in Dänemark")]
    [InlineData("Knochenjob Neuschwanstein: 24 Stunden hinter den Kulissen des Märchenschlosses", "deu", "Knochenjob Neuschwanstein: 24 Stunden hinter den Kulissen des Märchenschlosses")]
    [InlineData("Hladun/Lazarenko vollenden Märchen – Mol/Sörum mit 5. EM-Titel", "deu", "Hladun/Lazarenko vollenden Märchen – Mol/Sörum mit 5. EM-Titel")]



    // Additional Language Tests (OV/OmU)
    [InlineData("Folge 6: Die Bande (S02/E06) (Originalversion)", "und", "Folge 6: Die Bande (S02/E06)")]
    [InlineData("Folge 5: Die Lawine (S02/E05) (Originalversion)", "und", "Folge 5: Die Lawine (S02/E05)")]
    [InlineData("Film Title (OV)", "und", "Film Title")]
    [InlineData("Another Movie (OmU)", "und", "Another Movie")]

    // Bare ISO codes as the marker. ZDF tags the Dutch original version of "Blind Sherlock" this
    // way; unrecognized, the marker stayed in the title, the episode counted as the German version
    // and a second full video landed next to the first one instead of an audio track.
    [InlineData("Who you gonna call? (S01/E02) (nld)", "nld", "Who you gonna call? (S01/E02)")]
    [InlineData("Countdown (S01/E04) (nld)", "nld", "Countdown (S01/E04)")]
    [InlineData("Miese Ratte (S01/E05) (NLD)", "nld", "Miese Ratte (S01/E05)")]
    [InlineData("Some Title (eng)", "eng", "Some Title")]

    // A real language name still wins over a code found earlier in the title, because the code pass
    // only runs once every parenthesis has been offered a name.
    [InlineData("Ein Abend (ton) (Niederländisch)", "nld", "Ein Abend (ton)")]

    // Two-letter codes stay unrecognized on purpose: "is", "it", "no" and "so" are all languages,
    // and treating them as such would misread ordinary parenthetical text.
    [InlineData("Ein Film (nl)", "deu", "Ein Film (nl)")]
    [InlineData("Ein Film (de)", "deu", "Ein Film (de)")]

    // Three characters but not a code - digits and the OV markers must keep passing untouched.
    // ("Gnadenbrot (253) (Audiodeskription)" covers the digit case further up.)
    [InlineData("Another Movie (OmU) (157)", "und", "Another Movie (157)")]

    public void DetectLanguage_ShouldDetectAndClean(string inputTitle, string expectedLanguage, string expectedCleanedTitle)
    {
        // Act
        var result = _service.DetectLanguage(inputTitle);

        // Assert: Resolve applies the caller's default the way detection used to do internally, so
        // every expectation here is unchanged from before the finding was made explicit - which is
        // the point: the split separates "what the title said" from "what to assume", it does not
        // change what any of these titles end up tagged with.
        Assert.Equal(expectedLanguage, result.Resolve("deu"));
        Assert.Equal(expectedCleanedTitle, result.CleanedTitle);
    }

    [Theory]
    // The download side derives three-letter codes from the API, so a sidecar named with the
    // two-letter form used to scan as "en" while the same track was looked for as "eng". The two
    // never matched, the track counted as missing, and it was fetched again on every single run.
    [InlineData("S02E14 - Opfer.en.mka", "eng")]
    [InlineData("S02E14 - Opfer.eng.mka", "eng")]
    [InlineData("Serie.fr.mka", "fra")]
    [InlineData("Serie.fra.mka", "fra")]
    [InlineData("Serie.nl.mka", "nld")]
    public void DetectLanguage_ShouldNormalizeFilenameSuffix_ToTheThreeLetterForm(string fileName, string expectedLanguage)
    {
        // Act
        var result = _service.DetectLanguage(fileName);

        // Assert
        Assert.Equal(LanguageFinding.Named, result.Finding);
        Assert.Equal(expectedLanguage, result.LanguageCode);
    }

    [Theory]
    [InlineData("Film Title (OV)")]
    [InlineData("Another Movie (OmU)")]
    [InlineData("Folge 6: Die Bande (S02/E06) (Originalversion)")]
    public void DetectLanguage_ShouldReportOriginalVersion_SeparatelyFromAMissingLanguage(string title)
    {
        // Act
        var result = _service.DetectLanguage(title);

        // Assert: the marker is a fact about the item, so it survives on its own rather than being
        // flattened into a language code that says only "unknown".
        Assert.Equal(LanguageFinding.OriginalVersionUnnamed, result.Finding);
        Assert.Null(result.LanguageCode);

        // And it must not be answered with the channel default: an original version is precisely
        // the item that is not in the channel's usual language.
        Assert.Equal(LanguageCodes.Undetermined, result.Resolve("fra"));
    }

    [Theory]
    [InlineData("Gartenreise: Vielfältige Gartenkunst in Dänemark")]
    [InlineData("Heinz (S01/E08)")]
    public void DetectLanguage_ShouldReportNotFound_WhenTheTitleNamesNoLanguage(string title)
    {
        // Act
        var result = _service.DetectLanguage(title);

        // Assert: nothing was found, so the caller's default applies - and it really is the
        // caller's, which is what lets an ARTE.FR item default to French instead of German.
        Assert.Equal(LanguageFinding.NotFound, result.Finding);
        Assert.Null(result.LanguageCode);
        Assert.Equal("fra", result.Resolve("fra"));
        Assert.Equal("deu", result.Resolve("deu"));
    }

    [Fact]
    public void DetectLanguage_ShouldNeverEmitACodeTheRestOfThePluginCannotMatch()
    {
        // Every code the detector reports has to survive a round trip through the normalizer,
        // because that is the form every comparison downstream uses. This is the invariant the
        // two-letter filename suffix used to break.
        string[] titles =
        [
            "Am Limit (S02/E03) (Englisch)", "Some Title (eng)", "S02E14 - Opfer.en.mka",
            "Serie.fr.mka", "Ein Film (nl)", "Film Title (OV)", "Heinz (S01/E08)",
        ];

        foreach (var title in titles)
        {
            var result = _service.DetectLanguage(title);
            if (result.Finding != LanguageFinding.Named)
            {
                Assert.Null(result.LanguageCode);
                continue;
            }

            Assert.Equal(result.LanguageCode, LanguageCodes.Normalize(result.LanguageCode));
            Assert.Equal(3, result.LanguageCode!.Length);
        }
    }
}
