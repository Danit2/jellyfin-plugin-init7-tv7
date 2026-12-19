using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using Jellyfin.Plugin.Init7Tv7.Catalog;
using Jellyfin.Plugin.Init7Tv7.Epg;
using Xunit;

namespace Jellyfin.Plugin.Init7Tv7.Tests;

public class PictureIndexTests
{
    private const string Xmltv = """
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE tv SYSTEM "xmltv.dtd">
        <tv>
          <channel id="srf1"><display-name lang="de">SRF 1</display-name><icon src="https://api.tv.init7.net/media/logos/1102_SRF1.ch.png" /></channel>
          <channel id="x-zdf"><display-name lang="de">ZDF</display-name><display-name lang="fr">ZDF</display-name><icon src="https://api.tv.init7.net/media/logos/1120_ZDF.de.png" /></channel>
          <channel id="x-shf"><display-name lang="de">ShF</display-name></channel>
          <channel id="unknown"><display-name lang="de">Kein Init7-Sender</display-name></channel>
          <programme start="20261219190000 +0100" stop="20261219193000 +0100" channel="srf1">
            <title lang="de">Schweiz aktuell</title>
            <desc lang="de">Text</desc>
            <icon src="https://img.example/schweiz-aktuell.jpg" />
          </programme>
          <programme start="20261219193000 +0100" stop="20261219200000 +0100" channel="srf1">
            <title lang="de">Tagesschau</title>
            <icon src="https://img.example/tagesschau.jpg" />
            <icon src="https://img.example/second.jpg" />
          </programme>
          <programme start="20261219200500 +0100" stop="20261219210000 +0100" channel="srf1">
            <title lang="de">Meteo</title>
          </programme>
          <programme start="20261219201000 +0100" stop="20261219220000 +0100" channel="srf1">
            <title lang="de">Der Bestatter</title>
            <credits><actor>A</actor></credits>
            <icon src="https://img.example/bestatter.jpg" />
          </programme>
          <programme start="20261219190000 +0100" stop="20261219192000 +0100" channel="x-zdf"><title>heute</title><icon src="https://img.example/heute.jpg" /></programme>
          <programme start="20261219190000 +0100" stop="20261219192000 +0100" channel="x-shf"><icon src="https://img.example/shf.jpg" /><title>News</title></programme>
          <programme start="20261219190000 +0100" stop="20261219192000 +0100" channel="unknown"><title>X</title><icon src="https://img.example/x.jpg" /></programme>
          <programme start="20261201190000 +0100" stop="20261201192000 +0100" channel="srf1"><title>Alt</title><icon src="https://img.example/old.jpg" /></programme>
          <programme start="20261219210000 +0100" stop="20261219220000 +0100" channel="x-zdf"><title>Relativ</title><icon src="/relative.jpg" /></programme>
        </tv>
        """;

    private static readonly DateTime Now = new(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);

    private static List<Init7Channel> Channels() => new()
    {
        // Matched by Init7's canonical name.
        new Init7Channel { Key = "srf1", Name = "SRF 1 HD", CanonicalName = "srf1", TvgName = "SRF1.ch", Logo = "https://other/srf.png" },
        // Matched by the logo file name holding the tvg-name.
        new Init7Channel { Key = "zdf", Name = "ZDF Deutschland", TvgName = "ZDF.de", Logo = "https://other/zdf.png" },
        // Matched by name; "HD" is a separate word, the F in "ShF" is not.
        new Init7Channel { Key = "shf", Name = "ShF HD" },
        new Init7Channel { Key = "none", Name = "Ohne Bilder" },
    };

    [Fact]
    public void MatchesChannelsAndKeepsPicturesInTheWindow()
    {
        var index = Parse(Xmltv);

        Assert.Equal(3, index.Channels);
        Assert.Equal(5, index.Count);
        Assert.Equal("https://img.example/heute.jpg", index.Find("zdf", Utc(19, 18, 0), "heute"));
        Assert.Equal("https://img.example/shf.jpg", index.Find("shf", Utc(19, 18, 0), "News"));
        Assert.Null(index.Find("srf1", Utc(1, 18, 0), "Alt"));
        Assert.Null(index.Find("zdf", Utc(19, 20, 0), "Relativ"));
        Assert.Null(index.Find("none", Utc(19, 18, 0), "X"));
    }

    [Fact]
    public void FindsBySlotAndTitle()
    {
        var index = Parse(Xmltv);

        Assert.Equal("https://img.example/tagesschau.jpg", index.Find("srf1", Utc(19, 18, 30), "Tagesschau"));
        Assert.Equal("https://img.example/tagesschau.jpg", index.Find("srf1", Utc(19, 18, 31), null));

        // Same start without a title match is accepted only within two minutes.
        Assert.Equal("https://img.example/tagesschau.jpg", index.Find("srf1", Utc(19, 18, 32), "Etwas anderes"));
        Assert.Null(index.Find("srf1", Utc(19, 18, 34), "Etwas anderes"));

        // With the same title, ten minutes are fine.
        Assert.Equal("https://img.example/bestatter.jpg", index.Find("srf1", Utc(19, 19, 18), "Der Bestatter (2/6)"));

        // The programme without a picture (Meteo, 20:05) does not take the neighbour's picture.
        Assert.Null(index.Find("srf1", Utc(19, 19, 5), "Meteo"));
    }

    [Fact]
    public void ReadsGzip()
    {
        var bytes = new MemoryStream();
        using (var gz = new GZipStream(bytes, CompressionLevel.Fastest, leaveOpen: true))
        {
            var raw = Encoding.UTF8.GetBytes(Xmltv);
            gz.Write(raw, 0, raw.Length);
        }

        bytes.Position = 0;
        using var stream = PictureStore.Decompress(bytes);
        var index = PictureIndex.Parse(stream, Channels(), Now.AddDays(-1), Now.AddDays(5));

        Assert.Equal(5, index.Count);
    }

    [Fact]
    public void ParsesXmltvTimes()
    {
        Assert.Equal(new DateTime(2026, 12, 19, 18, 0, 0, DateTimeKind.Utc), PictureIndex.ParseTime("20261219190000 +0100"));
        Assert.Equal(new DateTime(2026, 7, 1, 20, 30, 0, DateTimeKind.Utc), PictureIndex.ParseTime("20260701163000 -0400"));
        Assert.Equal(new DateTime(2026, 12, 19, 19, 0, 0, DateTimeKind.Utc), PictureIndex.ParseTime("202612191900"));
        Assert.Null(PictureIndex.ParseTime("gestern"));
        Assert.Null(PictureIndex.ParseTime(null));
    }

    [Fact]
    public void FallbackPictureReachesTheGuide()
    {
        var program = new EpgProgram { Pk = "a", Key = "srf1", Title = "Tagesschau", StartUtc = Utc(19, 18, 30), EndUtc = Utc(19, 19, 0) };

        Assert.Equal("https://img/fallback.jpg", ProgramMapper.ToProgramInfo(program, "c", true, true, true, "https://img/fallback.jpg").ImageUrl);
        Assert.Null(ProgramMapper.ToProgramInfo(program, "c", true, true, false, "https://img/fallback.jpg").ImageUrl);

        program.ImageUrl = "https://img/init7.jpg";
        Assert.Equal("https://img/init7.jpg", ProgramMapper.ToProgramInfo(program, "c", true, true, true, "https://img/fallback.jpg").ImageUrl);
    }

    private static PictureIndex Parse(string xml)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        return PictureIndex.Parse(stream, Channels(), Now.AddDays(-1), Now.AddDays(5));
    }

    private static DateTime Utc(int day, int hour, int minute) => new(2026, 12, day, hour, minute, 0, DateTimeKind.Utc);
}
