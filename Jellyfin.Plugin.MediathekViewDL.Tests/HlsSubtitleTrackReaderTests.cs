using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.Protected;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

public class HlsSubtitleTrackReaderTests
{
    private const string MasterUrl = "https://manifest-arte.akamaized.net/api/manifest/v1/Generate/6b90ef57/de/XQ+KS+CHEV1/112349-001-A.m3u8";
    private const string Medias = "https://arte-cmafhls.akamaized.net/am/cmaf/112000/112300/112349-001-A/2026/medias/";

    // Trimmed from the real arte master playlist of "Life on Mars: Gefangen in den 70ern (1/8)".
    private const string ArteMasterPlaylist =
        "#EXTM3U\n" +
        "#EXT-X-MEDIA:TYPE=SUBTITLES,GROUP-ID=\"subtitle_0\",LANGUAGE=\"de\",NAME=\"Deutsch (automatische Untertitel)\",AUTOSELECT=YES,FORCED=YES,DEFAULT=NO,CHARACTERISTICS=\"tv.arte.subtitle.version.va-all\",URI=\"" + Medias + "112349-001-A_st_VA-ALL.m3u8\"\n" +
        "#EXT-X-MEDIA:TYPE=SUBTITLES,GROUP-ID=\"subtitle_0\",LANGUAGE=\"de\",NAME=\"Deutsch (Für Gehörlose und Schwerhörige)\",AUTOSELECT=YES,FORCED=NO,DEFAULT=NO,CHARACTERISTICS=\"tv.arte.subtitle.version.va-mal,public.accessibility.transcribes-spoken-dialog,public.accessibility.describes-music-and-sound\",URI=\"" + Medias + "112349-001-A_st_VA-MAL.m3u8\"\n" +
        "#EXT-X-MEDIA:TYPE=SUBTITLES,GROUP-ID=\"subtitle_0\",LANGUAGE=\"fr\",NAME=\"Französisch\",AUTOSELECT=YES,FORCED=NO,DEFAULT=NO,CHARACTERISTICS=\"tv.arte.subtitle.version.vo-fra,public.accessibility.transcribes-spoken-dialog\",URI=\"" + Medias + "112349-001-A_st_VO-FRA.m3u8\"\n" +
        "#EXT-X-MEDIA:TYPE=SUBTITLES,GROUP-ID=\"subtitle_0\",LANGUAGE=\"pl\",NAME=\"Polnisch\",AUTOSELECT=YES,FORCED=NO,DEFAULT=NO,URI=\"" + Medias + "112349-001-A_st_VO-POL.m3u8\"\n" +
        "#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID=\"audio_0\",LANGUAGE=\"de\",NAME=\"Deutsch\",URI=\"audio_de.m3u8\"\n" +
        "#EXT-X-STREAM-INF:BANDWIDTH=2000000,SUBTITLES=\"subtitle_0\"\n" +
        "video_720.m3u8\n";

    private readonly Dictionary<string, string> _responses = new(StringComparer.Ordinal);
    private readonly HlsSubtitleTrackReader _reader;

    public HlsSubtitleTrackReaderTests()
    {
        var handlerMock = new Mock<HttpMessageHandler>();
        handlerMock
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .Returns((HttpRequestMessage req, CancellationToken _) =>
                Task.FromResult(_responses.TryGetValue(req.RequestUri!.AbsoluteUri, out var content)
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) }
                    : new HttpResponseMessage(HttpStatusCode.NotFound)));

        _reader = new HlsSubtitleTrackReader(new HttpClient(handlerMock.Object), Mock.Of<ILogger<HlsSubtitleTrackReader>>());
    }

    [Fact]
    public async Task GetSubtitleTracksAsync_ShouldListEverySubtitleTrack_WithLanguageAndKind()
    {
        // Arrange
        _responses[MasterUrl] = ArteMasterPlaylist;

        // Act
        var tracks = await _reader.GetSubtitleTracksAsync(MasterUrl, CancellationToken.None);

        // Assert
        Assert.Equal(new[] { "deu.forced", "deu.sdh", "fra", "pol" }, tracks.Select(t => t.FileNameTag));
        Assert.Equal(Medias + "112349-001-A_st_VA-MAL.m3u8", tracks[1].PlaylistUrl);
        Assert.Equal("Deutsch (Für Gehörlose und Schwerhörige)", tracks[1].Name);
    }

    [Fact]
    public async Task GetSubtitleTracksAsync_ShouldReturnNothing_WhenTheUrlIsNotAnHlsPlaylist()
    {
        // Arrange
        const string Mp4Url = "https://rodlzdf-a.akamaihd.net/de/zdf/film_6660k_p37v17.mp4";

        // Act
        var tracks = await _reader.GetSubtitleTracksAsync(Mp4Url, CancellationToken.None);

        // Assert
        Assert.Empty(tracks);
    }

    [Fact]
    public async Task GetSubtitleTracksAsync_ShouldReturnNothing_WhenThePlaylistCannotBeRead()
    {
        // Arrange: nothing served, every request answers 404.

        // Act
        var tracks = await _reader.GetSubtitleTracksAsync(MasterUrl, CancellationToken.None);

        // Assert
        Assert.Empty(tracks);
    }

    [Fact]
    public async Task ResolveSubtitleFileUrlAsync_ShouldReturnTheSingleVttFile_ResolvedAgainstTheTrackPlaylist()
    {
        // Arrange: the real track playlist arte serves - one segment that is the whole file.
        var track = new HlsSubtitleTrack("deu", "Deutsch", false, true, Medias + "112349-001-A_st_VA-MAL.m3u8");
        _responses[track.PlaylistUrl] =
            "#EXTM3U\n#EXT-X-VERSION:7\n#EXT-X-TARGETDURATION:3115\n#EXT-X-MEDIA-SEQUENCE:1\n#EXT-X-PLAYLIST-TYPE:VOD\n#EXTINF:3115,\n112349-001-A_st_VA-MAL.vtt\n#EXT-X-ENDLIST\n";

        // Act
        var fileUrl = await _reader.ResolveSubtitleFileUrlAsync(track, CancellationToken.None);

        // Assert
        Assert.Equal(Medias + "112349-001-A_st_VA-MAL.vtt", fileUrl);
    }

    [Fact]
    public async Task ResolveSubtitleFileUrlAsync_ShouldReturnNull_WhenTheTrackIsSplitIntoSegments()
    {
        // Arrange
        var track = new HlsSubtitleTrack("deu", "Deutsch", false, false, Medias + "segmented.m3u8");
        _responses[track.PlaylistUrl] = "#EXTM3U\n#EXTINF:6,\nseg1.vtt\n#EXTINF:6,\nseg2.vtt\n#EXT-X-ENDLIST\n";

        // Act
        var fileUrl = await _reader.ResolveSubtitleFileUrlAsync(track, CancellationToken.None);

        // Assert
        Assert.Null(fileUrl);
    }
}
