using System;
using System.Linq;
using Jellyfin.Plugin.Init7Tv7.Streaming.Ts;
using Xunit;

namespace Jellyfin.Plugin.Init7Tv7.Tests;

public class TsStreamProcessorTests
{
    private static (CollectingSink Sink, TsStreamProcessor Processor) Run(TsTestStream stream, TsProcessorOptions? options = null, long clock = 0)
    {
        var sink = new CollectingSink();
        var processor = new TsStreamProcessor(sink, options ?? new TsProcessorOptions(), () => clock);
        foreach (var datagram in stream.Datagrams())
        {
            processor.Process(datagram);
        }

        return (sink, processor);
    }

    [Fact]
    public void OutputStartsWithPatPmtAndKeyframe()
    {
        var (sink, processor) = Run(TsTestStream.Typical(40));

        Assert.True(processor.HasStarted);
        Assert.Equal(0, CollectingSink.Pid(sink.Packets[0]));
        Assert.Equal(TsTestStream.PmtPid, CollectingSink.Pid(sink.Packets[1]));

        var firstVideo = sink.Packets.First(p => CollectingSink.Pid(p) == TsTestStream.VideoPid);
        Assert.True(CollectingSink.Pusi(firstVideo));
        int offset = 5 + firstVideo[4];
        // PES start code, then AUD and the SPS of the key frame.
        Assert.Equal(new byte[] { 0, 0, 1, 0xE0 }, firstVideo.Skip(offset).Take(4).ToArray());
        Assert.Contains((byte)0x67, firstVideo.Skip(offset).Take(40).ToArray());

        // Nothing of the other streams before the first video packet.
        int firstVideoIndex = sink.Packets.IndexOf(firstVideo);
        Assert.All(sink.Packets.Take(firstVideoIndex), p => Assert.True(CollectingSink.Pid(p) is 0 or TsTestStream.PmtPid));
    }

    [Fact]
    public void PmtListsOnlyKeptStreamsInOutputOrder()
    {
        var options = new TsProcessorOptions { Layout = new TsLayoutOptions { KeepSubtitles = true } };
        var (sink, processor) = Run(TsTestStream.Typical(20), options);
        var pmt = sink.FirstPmt();

        Assert.NotNull(pmt);
        var pids = pmt!.Streams.Select(s => s.Pid).ToArray();
        Assert.Equal(
            new[] { TsTestStream.VideoPid, TsTestStream.Mp2Pid, TsTestStream.Ac3Pid, TsTestStream.CleanPid, TsTestStream.AdPid, TsTestStream.TeletextPid },
            pids);
        Assert.Equal(TsTestStream.VideoPid, pmt.PcrPid);

        var layout = processor.Layout!;
        Assert.Equal(AudioPurpose.Main, layout.Audio[0].Purpose);
        Assert.Equal(AudioPurpose.CleanAudio, layout.Audio[2].Purpose);
        Assert.Equal("deu", layout.Audio[2].Language);
        Assert.Equal(AudioPurpose.AudioDescription, layout.Audio[3].Purpose);
        Assert.Equal(6, layout.Audio[1].AnnouncedChannels);
    }

    [Fact]
    public void SurroundFirstAndRemoveDescription()
    {
        var options = new TsProcessorOptions
        {
            Layout = new TsLayoutOptions { PreferSurroundAudio = true, RemoveAudioDescription = true, KeepSubtitles = false },
        };
        var (sink, _) = Run(TsTestStream.Typical(20), options);
        var pids = sink.FirstPmt()!.Streams.Select(s => s.Pid).ToArray();

        Assert.Equal(new[] { TsTestStream.VideoPid, TsTestStream.Ac3Pid, TsTestStream.Mp2Pid, TsTestStream.CleanPid }, pids);
        Assert.DoesNotContain(sink.Packets, p => CollectingSink.Pid(p) is TsTestStream.AdPid or TsTestStream.TeletextPid);
    }

    [Fact]
    public void RemovesNullAndDataPackets()
    {
        var (sink, processor) = Run(TsTestStream.Typical(30));

        Assert.DoesNotContain(sink.Packets, p => CollectingSink.Pid(p) is 0x1FFF or TsTestStream.Scte35Pid);
        Assert.True(processor.Stats.NullPackets > 0);
        Assert.True(processor.Stats.DroppedPackets > 0);
    }

    [Fact]
    public void OutputHasContinuousCountersAndValidTables()
    {
        var (sink, _) = Run(TsTestStream.Typical(60));

        // Feed the output into a second processor: it must see no continuity errors.
        var check = new CollectingSink();
        var second = new TsStreamProcessor(check, new TsProcessorOptions(), () => 0);
        foreach (var p in sink.Packets)
        {
            second.Process(p);
        }

        Assert.Equal(0, second.Stats.ContinuityErrors);
        Assert.True(second.HasStarted);
    }

    [Fact]
    public void CountsLostPackets()
    {
        var stream = TsTestStream.Typical(30);
        int index = stream.Packets.FindIndex(20, p => CollectingSink.Pid(p) == TsTestStream.VideoPid && !CollectingSink.Pusi(p));
        stream.Packets.RemoveAt(index);

        var (_, processor) = Run(stream);

        Assert.Equal(1, processor.Stats.ContinuityErrors);
    }

    [Fact]
    public void MarksEveryKeyframeAtAPat()
    {
        var (sink, processor) = Run(TsTestStream.Typical(64, gop: 12, firstKeyframe: 3));

        // Key frames at 3, 15, 27, 39, 51, 63.
        Assert.Equal(6, sink.RandomAccess.Count);
        Assert.Equal(6, processor.Stats.Keyframes);
        foreach (var position in sink.RandomAccess)
        {
            Assert.Equal(0, position % 188);
            var packet = sink.Packets[(int)(position / 188)];
            Assert.Equal(0, CollectingSink.Pid(packet));
            Assert.Equal(TsTestStream.PmtPid, CollectingSink.Pid(sink.Packets[(int)(position / 188) + 1]));
        }
    }

    [Fact]
    public void FindsKeyframesWithoutRandomAccessFlag()
    {
        var (sink, processor) = Run(TsTestStream.Typical(40, gop: 10, randomAccessFlag: false));

        Assert.True(processor.HasStarted);
        Assert.Equal(4, sink.RandomAccess.Count);
    }

    [Fact]
    public void ReadsVideoFingerprint()
    {
        var (_, processor) = Run(TsTestStream.Typical(20));

        Assert.Equal(new VideoFingerprint("h264", 1920, 1080, true), processor.Fingerprint);
    }

    [Fact]
    public void StartsAfterTimeoutWithoutKeyframe()
    {
        var stream = TsTestStream.Typical(40, firstKeyframe: 1000);
        long now = 0;
        var sink = new CollectingSink();
        var processor = new TsStreamProcessor(sink, new TsProcessorOptions { StartTimeoutMs = 3000 }, () => now);
        var datagrams = stream.Datagrams().ToList();
        for (int i = 0; i < datagrams.Count; i++)
        {
            now = i * 100;
            processor.Process(datagrams[i]);
        }

        Assert.True(processor.HasStarted);
        Assert.Equal(0, CollectingSink.Pid(sink.Packets[0]));
    }

    [Fact]
    public void StripsRtpHeaders()
    {
        var stream = TsTestStream.Typical(30);
        var plain = Run(stream).Sink.Packets.Count;

        var sink = new CollectingSink();
        var processor = new TsStreamProcessor(sink, new TsProcessorOptions(), () => 0);
        ushort seq = 0;
        foreach (var d in stream.Datagrams())
        {
            var rtp = new byte[12 + d.Length];
            rtp[0] = 0x80;
            rtp[1] = 33;
            rtp[2] = (byte)(seq >> 8);
            rtp[3] = (byte)seq++;
            d.CopyTo(rtp, 12);
            processor.Process(rtp);
        }

        Assert.Equal(plain, sink.Packets.Count);
    }

    [Fact]
    public void HandlesUnalignedChunks()
    {
        var stream = TsTestStream.Typical(30);
        var expected = Run(stream).Sink.Packets.Count;
        var bytes = stream.ToBytes();

        var sink = new CollectingSink();
        var processor = new TsStreamProcessor(sink, new TsProcessorOptions(), () => 0);
        for (int i = 0; i < bytes.Length; i += 1000)
        {
            processor.Process(bytes.AsSpan(i, System.Math.Min(1000, bytes.Length - i)));
        }

        Assert.Equal(expected, sink.Packets.Count);
    }

    [Fact]
    public void KeepsLayoutOnCompatiblePmtUpdate()
    {
        var stream = TsTestStream.Typical(20);
        stream.PmtVersion = 1;
        stream.AddPat();
        stream.AddPmt(withScte: false);
        for (int i = 0; i < 5; i++)
        {
            stream.AddVideoFrame(false, false);
        }

        var (_, processor) = Run(stream);

        Assert.Equal(0, processor.LayoutGeneration);
    }

    [Fact]
    public void KeepsLayoutWhenAnAudioTrackDisappears()
    {
        var stream = TsTestStream.Typical(20);
        stream.PmtVersion = 3;
        stream.IncludeAudioDescription = false;
        stream.AddPat();
        stream.AddPmt();
        stream.AddVideoFrame(true, true);

        var (sink, processor) = Run(stream);

        Assert.Equal(0, processor.LayoutGeneration);
        Assert.Equal(4, processor.Layout!.Audio.Count);
        Assert.Equal(TsTestStream.AdPid, sink.FirstPmt()!.Streams[4].Pid);
    }

    [Fact]
    public void ChangesLayoutWhenVideoPidChanges()
    {
        var stream = TsTestStream.Typical(20);
        stream.PmtVersion = 2;
        stream.VideoPidInPmt = 0x200;
        stream.AddPat();
        stream.AddPmt();

        var (_, processor) = Run(stream);

        Assert.Equal(1, processor.LayoutGeneration);
        Assert.Equal(0x200, processor.Layout!.VideoPid);
    }
}
