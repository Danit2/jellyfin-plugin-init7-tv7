using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.Init7Tv7.Streaming.Ts;
using Xunit;

namespace Jellyfin.Plugin.Init7Tv7.Tests;

public class GapTests
{
    private const long Start = 900_000;

    [Fact]
    public void GapResumesAtKeyframeWithContinuousTimestamps()
    {
        var stream = TsTestStream.Timed(120, gop: 25, startPts: Start);
        var (sink, processor) = RunWithGap(stream, lostFrom: 40, lostTo: 70, bridge: true);

        // Frames 40..69 never arrived; 70..74 are dropped until the key frame of frame 75.
        var video = VideoPts(sink);
        Assert.Equal(Enumerable.Range(0, 40 + 45).Select(f => Start + (f * 3600L)), video);

        var audio = Pts(sink, TsTestStream.Mp2Pid);
        Assert.True(audio.Zip(audio.Skip(1)).All(x => x.Second - x.First == 3600), "audio timeline has a jump");

        var pcr = Pcr(sink);
        Assert.True(pcr.Zip(pcr.Skip(1)).All(x => x.Second - x.First == 3600), "PCR has a jump");

        Assert.Equal(1, processor.Stats.Gaps);
        Assert.Equal(1400, processor.Stats.BridgedMs);
        Assert.True(processor.Stats.GapDroppedPackets > 0);
        Assert.True(IsKeyframeAfter(sink, Start + (40 * 3600L)), "output does not resume at a key frame");
    }

    [Fact]
    public void WithoutBridgingTimestampsStayButOutputStillWaitsForKeyframe()
    {
        var stream = TsTestStream.Timed(120, gop: 25, startPts: Start);
        var (sink, processor) = RunWithGap(stream, lostFrom: 40, lostTo: 70, bridge: false);

        var video = VideoPts(sink);
        var expected = Enumerable.Range(0, 40).Concat(Enumerable.Range(75, 45)).Select(f => Start + (f * 3600L));
        Assert.Equal(expected, video);
        Assert.Equal(0, processor.Stats.BridgedMs);
        Assert.Equal(1, processor.Stats.Gaps);
    }

    [Fact]
    public void SilenceWithoutLossChangesNothing()
    {
        // The receiving thread was late, but every packet is still there (it waited in the socket buffer).
        var stream = TsTestStream.Timed(120, gop: 25, startPts: Start);
        var reference = new CollectingSink();
        var plain = new TsStreamProcessor(reference, new TsProcessorOptions(), () => 0);
        foreach (var d in Chunk(stream.Packets))
        {
            plain.Process(d);
        }

        var sink = new CollectingSink();
        var processor = new TsStreamProcessor(sink, new TsProcessorOptions(), () => 0);
        var first = stream.Packets.Take(stream.FrameStarts[50]).ToList();
        var rest = stream.Packets.Skip(stream.FrameStarts[50]).ToList();
        foreach (var d in Chunk(first))
        {
            processor.Process(d);
        }

        processor.NotifySilence();
        foreach (var d in Chunk(rest))
        {
            processor.Process(d);
        }

        Assert.Equal(0, processor.Stats.Gaps);
        Assert.Equal(reference.Packets.Count, sink.Packets.Count);
        Assert.Equal(VideoPts(reference), VideoPts(sink));
    }

    [Fact]
    public void TwoGapsAddUp()
    {
        var stream = TsTestStream.Timed(200, gop: 25, startPts: Start);
        var sink = new CollectingSink();
        var processor = new TsStreamProcessor(sink, new TsProcessorOptions(), () => 0);
        Feed(processor, stream, 0, 30);
        processor.NotifySilence();
        Feed(processor, stream, 45, 110);
        processor.NotifySilence();
        Feed(processor, stream, 130, 200);

        var video = VideoPts(sink);
        Assert.True(video.Zip(video.Skip(1)).All(x => x.Second - x.First == 3600), "video timeline has a jump");
        Assert.Equal(2, processor.Stats.Gaps);
    }

    [Fact]
    public void TimestampsWrapAround()
    {
        long start = (1L << 33) - (40 * 3600L);
        var stream = TsTestStream.Timed(120, gop: 25, startPts: start);
        var (sink, processor) = RunWithGap(stream, lostFrom: 20, lostTo: 60, bridge: true);

        var video = VideoPts(sink);
        long mask = (1L << 33) - 1;
        var jumps = video.Zip(video.Skip(1)).Where(x => ((x.Second - x.First) & mask) != 3600).Select(x => x.First + "->" + x.Second).ToList();
        Assert.True(jumps.Count == 0, "video timeline has a jump: " + string.Join(", ", jumps));
        Assert.Equal(1, processor.Stats.Gaps);
    }

    private static (CollectingSink Sink, TsStreamProcessor Processor) RunWithGap(TsTestStream stream, int lostFrom, int lostTo, bool bridge)
    {
        var sink = new CollectingSink();
        var processor = new TsStreamProcessor(sink, new TsProcessorOptions { BridgeGaps = bridge }, () => 0);
        Feed(processor, stream, 0, lostFrom);
        processor.NotifySilence();
        Feed(processor, stream, lostTo, stream.FrameStarts.Count);
        return (sink, processor);
    }

    private static void Feed(TsStreamProcessor processor, TsTestStream stream, int fromFrame, int toFrame)
    {
        int from = stream.FrameStarts[fromFrame];
        int to = toFrame < stream.FrameStarts.Count ? stream.FrameStarts[toFrame] : stream.Packets.Count;
        foreach (var d in Chunk(stream.Packets.Skip(from).Take(to - from).ToList()))
        {
            processor.Process(d);
        }
    }

    private static IEnumerable<byte[]> Chunk(List<byte[]> packets)
    {
        for (int i = 0; i < packets.Count; i += 7)
        {
            yield return packets.Skip(i).Take(7).SelectMany(p => p).ToArray();
        }
    }

    private static List<long> VideoPts(CollectingSink sink) => Pts(sink, TsTestStream.VideoPid);

    private static List<long> Pts(CollectingSink sink, int pid)
    {
        var list = new List<long>();
        foreach (var p in sink.Packets.Where(p => CollectingSink.Pid(p) == pid && CollectingSink.Pusi(p)))
        {
            int offset = PayloadOffset(p);
            if (p[offset] == 0 && p[offset + 1] == 0 && p[offset + 2] == 1 && (p[offset + 7] & 0x80) != 0)
            {
                list.Add(TsTestStream.DecodeTimestamp(p.AsSpan(offset + 9)));
            }
        }

        return list;
    }

    private static List<long> Pcr(CollectingSink sink)
    {
        var list = new List<long>();
        foreach (var p in sink.Packets.Where(p => (p[3] & 0x20) != 0 && p[4] >= 7 && (p[5] & 0x10) != 0))
        {
            list.Add(((long)p[6] << 25) | ((long)p[7] << 17) | ((long)p[8] << 9) | ((long)p[9] << 1) | ((long)p[10] >> 7));
        }

        return list;
    }

    private static bool IsKeyframeAfter(CollectingSink sink, long pts)
    {
        foreach (var p in sink.Packets.Where(p => CollectingSink.Pid(p) == TsTestStream.VideoPid && CollectingSink.Pusi(p)))
        {
            int offset = PayloadOffset(p);
            if (TsTestStream.DecodeTimestamp(p.AsSpan(offset + 9)) == pts)
            {
                return (p[3] & 0x20) != 0 && (p[5] & 0x40) != 0;
            }
        }

        return false;
    }

    private static int PayloadOffset(byte[] p) => (p[3] & 0x20) != 0 ? 5 + p[4] : 4;
}
