using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class ZdfSubtitleUrlTests
{
    [Theory]
    [InlineData("https://utstreaming.zdf.de/mtt/zdf/26/12/film/3/F1055381_hoh_deu_James_Bond_Der_Morgen_stirbt_nie_080413.xml", "deu")]
    [InlineData("https://utstreaming.zdf.de/mtt/zdf/26/12/film/3/F1055381_hoh_eng_Some_Film.vtt", "eng")]
    public void TryGetHearingImpairedLanguage_ShouldReadTheMarkerFromTheFileName(string url, string expected)
    {
        // Arrange (the URL is the input)

        // Act
        var found = ZdfSubtitleUrl.TryGetHearingImpairedLanguage(url, out var language);

        // Assert
        Assert.True(found);
        Assert.Equal(expected, language);
    }

    [Theory]
    [InlineData("https://utstreaming.zdf.de/mtt/zdf/26/12/film/3/F1055381_deu_Some_Film.xml")]
    [InlineData("https://api.ardmediathek.de/player-service/subtitle/ebutt/urn:ard:subtitle:hoh_deu_x")]
    [InlineData("https://utstreaming.zdf.de/mtt/zdf/hoh_deu_folder/plain.xml")]
    [InlineData(null)]
    public void TryGetHearingImpairedLanguage_ShouldReturnFalse_WhenTheFileIsNotMarked(string? url)
    {
        // Arrange (the URL is the input)

        // Act
        var found = ZdfSubtitleUrl.TryGetHearingImpairedLanguage(url, out var language);

        // Assert
        Assert.False(found);
        Assert.Null(language);
    }
}
