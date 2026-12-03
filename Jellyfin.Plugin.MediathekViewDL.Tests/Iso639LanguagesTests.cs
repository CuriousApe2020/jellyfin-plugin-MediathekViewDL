using System;
using System.Globalization;
using System.Linq;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;

namespace Jellyfin.Plugin.MediathekViewDL.Tests
{
    public class Iso639LanguagesTests
    {
        [Fact]
        public void Table_ShouldNotListTheSameLanguageTwice()
        {
            var twoLetter = Iso639Languages.Entries.Select(e => e.TwoLetterCode).ToList();
            var threeLetter = Iso639Languages.Entries.Select(e => e.ThreeLetterCode).ToList();

            Assert.Equal(twoLetter.Count, twoLetter.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.Equal(threeLetter.Count, threeLetter.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        }

        [Fact]
        public void Table_ShouldBeWellFormed()
        {
            Assert.NotEmpty(Iso639Languages.Entries);

            foreach (var entry in Iso639Languages.Entries)
            {
                Assert.Equal(2, entry.TwoLetterCode.Length);
                Assert.Equal(3, entry.ThreeLetterCode.Length);
                Assert.Equal(entry.TwoLetterCode.ToLowerInvariant(), entry.TwoLetterCode);
                Assert.Equal(entry.ThreeLetterCode.ToLowerInvariant(), entry.ThreeLetterCode);
                Assert.NotEmpty(entry.Names);
                Assert.All(entry.Names, name => Assert.False(string.IsNullOrWhiteSpace(name)));
            }
        }

        [Theory]
        // ISO 639-2 has two sets of codes for these, and .NET's ThreeLetterISOLanguageName - which
        // is what already sits in file names and Matroska tags - uses the /T (terminological) one.
        // Picking a /B (bibliographic) code here would tag tracks with something the rest of the
        // plugin, and Jellyfin, do not recognize.
        [InlineData("de", "deu")] // not "ger"
        [InlineData("fr", "fra")] // not "fre"
        [InlineData("nl", "nld")] // not "dut"
        [InlineData("cs", "ces")] // not "cze"
        [InlineData("el", "ell")] // not "gre"
        [InlineData("fa", "fas")] // not "per"
        [InlineData("ro", "ron")] // not "rum"
        [InlineData("sk", "slk")] // not "slo"
        [InlineData("sq", "sqi")] // not "alb"
        [InlineData("hy", "hye")] // not "arm"
        [InlineData("ka", "kat")] // not "geo"
        [InlineData("mk", "mkd")] // not "mac"
        [InlineData("is", "isl")] // not "ice"
        [InlineData("zh", "zho")] // not "chi"
        [InlineData("eu", "eus")] // not "baq"
        [InlineData("cy", "cym")] // not "wel"
        public void Table_ShouldUseTheTerminologicalCode(string twoLetter, string expectedThreeLetter)
        {
            Assert.Equal(expectedThreeLetter, Iso639Languages.ToThreeLetter(twoLetter));
        }

        [Fact]
        public void Table_ShouldAgreeWithTheRuntimesOwnCodes()
        {
            // Cross-check against the runtime's globalization data where it is available. The table
            // exists because that data cannot be relied on, not because it is wrong - so wherever
            // the runtime does answer, the two must agree. This is what catches a typo in the
            // table, which would otherwise only show up as mis-tagged files.
            if (Iso639Languages.ToThreeLetter("de") is null)
            {
                return;
            }

            foreach (var entry in Iso639Languages.Entries)
            {
                string runtimeCode;
                try
                {
                    runtimeCode = new CultureInfo(entry.TwoLetterCode).ThreeLetterISOLanguageName;
                }
                catch (CultureNotFoundException)
                {
                    continue;
                }

                // "ivl" is the invariant culture answering because this host has no real data.
                if (string.IsNullOrWhiteSpace(runtimeCode) || runtimeCode.Equals("ivl", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                Assert.Equal(runtimeCode, entry.ThreeLetterCode);
            }
        }

        [Fact]
        public void Normalize_ShouldResolveEveryTableEntry_WithoutTheRuntimesHelp()
        {
            foreach (var entry in Iso639Languages.Entries)
            {
                Assert.Equal(entry.ThreeLetterCode, LanguageCodes.Normalize(entry.TwoLetterCode));
                Assert.Equal(entry.ThreeLetterCode, LanguageCodes.Normalize(entry.ThreeLetterCode));
                Assert.Equal(entry.ThreeLetterCode, LanguageCodes.Normalize(entry.TwoLetterCode.ToUpperInvariant()));
                Assert.False(LanguageCodes.IsUndetermined(entry.TwoLetterCode));
            }
        }

        [Fact]
        public void Detection_ShouldRecognizeEveryNameTheTableLists()
        {
            var service = new LanguageDetectionService();

            foreach (var entry in Iso639Languages.Entries)
            {
                foreach (var name in entry.Names)
                {
                    var result = service.DetectLanguage($"Irgendein Titel ({name})");

                    Assert.Equal(LanguageFinding.Named, result.Finding);
                    Assert.Equal(entry.ThreeLetterCode, result.LanguageCode);
                    Assert.Equal("Irgendein Titel", result.CleanedTitle);
                }
            }
        }

        [Fact]
        public void Detection_ShouldRecognizeTheMarkersTheGermanBroadcastersActuallyUse()
        {
            // The concrete regression: with the vocabulary derived from culture data alone, a host
            // without full ICU recognized none of these, so every foreign-language item silently
            // counted as German and was filed as a duplicate of the German version.
            var service = new LanguageDetectionService();

            Assert.Equal("eng", service.DetectLanguage("Am Limit (Englisch)").LanguageCode);
            Assert.Equal("fra", service.DetectLanguage("Heinz (Französisch)").LanguageCode);
            Assert.Equal("nld", service.DetectLanguage("Ein Abend (Niederländisch)").LanguageCode);
            Assert.Equal("spa", service.DetectLanguage("Ein Film (Spanisch)").LanguageCode);
            Assert.Equal("ita", service.DetectLanguage("Ein Film (Italienisch)").LanguageCode);
            Assert.Equal("pol", service.DetectLanguage("Ein Film (Polnisch)").LanguageCode);
        }
    }
}
