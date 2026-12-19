using System;
using System.Collections.Generic;
using Jellyfin.Plugin.Init7Tv7.Catalog;
using Jellyfin.Plugin.Init7Tv7.Epg;
using Jellyfin.Plugin.Init7Tv7.Streaming.Ts;
using Xunit;

namespace Jellyfin.Plugin.Init7Tv7.Tests;

public class ParserTests
{
    [Fact]
    public void Crc32MatchesMpegReference()
    {
        // CRC-32/MPEG-2 check value of "123456789".
        Assert.Equal(0x0376E6E7u, Crc32Mpeg.Compute(System.Text.Encoding.ASCII.GetBytes("123456789")));
    }

    [Fact]
    public void BuiltSectionsAreValid()
    {
        var pat = PmtLayout.BuildPatSection(1, 17201, 0x1000, 3);
        Assert.True(Crc32Mpeg.IsValidSection(pat));
        Assert.True(PmtParser.TryParsePat(pat, out int tsId, out int program, out int pmtPid));
        Assert.Equal(1, tsId);
        Assert.Equal(17201, program);
        Assert.Equal(0x1000, pmtPid);
    }

    [Fact]
    public void SectionAssemblerJoinsPackets()
    {
        var body = new byte[300];
        for (int i = 0; i < body.Length; i++)
        {
            body[i] = (byte)i;
        }

        var section = TsTestStream.Section(0x02, 1, 0, body);
        var assembler = new PsiSectionAssembler();
        var sections = new List<byte[]>();

        var first = new byte[184];
        first[0] = 0; // pointer
        Array.Copy(section, 0, first, 1, 183);
        assembler.Push(true, first, sections);
        Assert.Empty(sections);

        var second = new byte[184];
        Array.Fill(second, (byte)0xFF);
        Array.Copy(section, 183, second, 0, section.Length - 183);
        assembler.Push(false, second, sections);

        Assert.Single(sections);
        Assert.Equal(section, sections[0]);
    }

    [Theory]
    [InlineData("6.0.", 7, 1)]
    [InlineData("3.4/5.", 4, 5)]
    [InlineData("0.11.0/1", 1, 12)]
    [InlineData("7..", 8, null)]
    [InlineData(".3.", null, 4)]
    public void ParsesEpisodeNumbers(string value, int? season, int? episode)
    {
        var parsed = EpisodeNumber.Parse(value);
        Assert.NotNull(parsed);
        Assert.Equal(season, parsed!.Season);
        Assert.Equal(episode, parsed.Episode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("2025..")]
    [InlineData("abc")]
    public void IgnoresInvalidEpisodeNumbers(string value)
    {
        Assert.Null(EpisodeNumber.Parse(value));
    }

    [Fact]
    public void ParsesM3u()
    {
        const string text = "#EXTM3U\n"
            + "#EXTINF:-1 tvg-name=\"SRF1.ch\" tvg-logo=\"https://example.org/srf1.png\" group-title=\"de\",SRF 1 HD\n"
            + "udp://@233.50.230.80:5000\n"
            + "#EXTINF:-1 tvg-name=\"RTS1.ch\" group-title=\"fr\",RTS 1, HD\r\n"
            + "rtp://233.50.230.81:5000\r\n";

        var entries = M3uParser.Parse(text);

        Assert.Equal(2, entries.Count);
        Assert.Equal("SRF 1 HD", entries[0].Name);
        Assert.Equal("SRF1.ch", entries[0].Attr("tvg-name"));
        Assert.Equal("https://example.org/srf1.png", entries[0].Attr("tvg-logo"));
        Assert.Equal("de", entries[0].Attr("group-title"));
        Assert.Equal("RTS 1, HD", entries[1].Name);
        Assert.Equal("233.50.230.80:5000", M3uParser.AddressFromUrl(entries[0].Url));
        Assert.Equal("233.50.230.81:5000", M3uParser.AddressFromUrl(entries[1].Url));
        Assert.Null(M3uParser.AddressFromUrl("https://example.org/live.m3u8"));
    }

    [Fact]
    public void ParsesH264Sps()
    {
        var fp = VideoHeaderParser.TryParse("h264", Convert.FromHexString("00000001" + "67f40028919b280f0089f97011000003000100000300321f162d96"));
        Assert.Equal(new VideoFingerprint("h264", 1920, 1080, true), fp);

        var progressive = VideoHeaderParser.TryParse("h264", Convert.FromHexString("00000001" + "67f40020919b280a00b76022000003000200000300c81e30632c"));
        Assert.Equal(new VideoFingerprint("h264", 1280, 720, false), progressive);
    }

    [Fact]
    public void ParsesHevcSps()
    {
        var fp = VideoHeaderParser.TryParse("hevc", Convert.FromHexString("00000001" + "4201010408000003009e0800000300007b90007810021cb2cacd24995e02dc080800100000030010000003032080"));
        Assert.Equal(new VideoFingerprint("hevc", 1920, 1080, false), fp);
    }

    [Fact]
    public void ParsesMpeg2SequenceHeader()
    {
        var fp = VideoHeaderParser.TryParse("mpeg2video", Convert.FromHexString("000001b32d024013ffffe018000001b5148200010000000001b8"));
        Assert.Equal(new VideoFingerprint("mpeg2video", 720, 576, true), fp);
    }

    [Fact]
    public void ClassifiesAudioDescriptors()
    {
        var ad = new ElementaryStreamInfo { StreamType = 0x03, Descriptors = TsTestStream.Iso639("deu", 3) };
        PmtParser.Classify(ad);
        Assert.Equal(AudioPurpose.AudioDescription, ad.Purpose);

        var clean = new ElementaryStreamInfo
        {
            StreamType = 0x03,
            Descriptors = Concat(TsTestStream.Iso639("nar", 0), TsTestStream.Supplementary(2, "fra")),
        };
        PmtParser.Classify(clean);
        Assert.Equal(AudioPurpose.CleanAudio, clean.Purpose);
        Assert.Equal("fra", clean.Language);

        var ac3 = new ElementaryStreamInfo { StreamType = 0x06, Descriptors = new byte[] { 0x6A, 2, 0x80, 0x44 } };
        PmtParser.Classify(ac3);
        Assert.Equal(EsKind.Audio, ac3.Kind);
        Assert.Equal("ac3", ac3.Codec);
        Assert.Equal(6, ac3.AnnouncedChannels);

        var data = new ElementaryStreamInfo { StreamType = 0x06, Descriptors = Array.Empty<byte>() };
        PmtParser.Classify(data);
        Assert.Equal(EsKind.Other, data.Kind);
    }

    private static byte[] Concat(byte[] a, byte[] b)
    {
        var r = new byte[a.Length + b.Length];
        a.CopyTo(r, 0);
        b.CopyTo(r, a.Length);
        return r;
    }
}
