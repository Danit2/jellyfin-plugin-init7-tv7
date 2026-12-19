using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Jellyfin.Plugin.Init7Tv7.Streaming.Ts;

namespace Jellyfin.Plugin.Init7Tv7.Tests;

/// <summary>
/// Builds synthetic MPEG-TS streams shaped like an Init7 multicast (video, several audio tracks, teletext, SCTE-35, null packets).
/// </summary>
internal sealed class TsTestStream
{
    public const int PmtPid = 0x1000;
    public const int VideoPid = 0x100;
    public const int Mp2Pid = 0x101;
    public const int Ac3Pid = 0x102;
    public const int AdPid = 0x103;
    public const int TeletextPid = 0x104;
    public const int Scte35Pid = 0x105;
    public const int CleanPid = 0x106;

    /// <summary>A real H.264 SPS (1920x1080 interlaced) produced by x264.</summary>
    public static readonly byte[] H264Sps1080i = Convert.FromHexString("67f40028919b280f0089f97011000003000100000300321f162d96");

    private readonly Dictionary<int, int> _cc = new();

    public List<byte[]> Packets { get; } = new();

    public int PmtVersion { get; set; }

    public int VideoPidInPmt { get; set; } = VideoPid;

    public bool IncludeAudioDescription { get; set; } = true;

    public static byte[] Section(byte tableId, int extension, int version, byte[] body)
    {
        var bytes = new List<byte>
        {
            tableId,
            0,
            0,
            (byte)(extension >> 8),
            (byte)extension,
            (byte)(0xC1 | ((version & 0x1F) << 1)),
            0,
            0,
        };
        bytes.AddRange(body);
        int length = bytes.Count - 3 + 4;
        bytes[1] = (byte)(0xB0 | (length >> 8));
        bytes[2] = (byte)length;
        uint crc = Crc32Mpeg.Compute(bytes.ToArray());
        bytes.Add((byte)(crc >> 24));
        bytes.Add((byte)(crc >> 16));
        bytes.Add((byte)(crc >> 8));
        bytes.Add((byte)crc);
        return bytes.ToArray();
    }

    public static byte[] Iso639(string lang, byte audioType)
    {
        var b = new List<byte> { 0x0A, 4 };
        b.AddRange(Encoding.ASCII.GetBytes(lang));
        b.Add(audioType);
        return b.ToArray();
    }

    public static byte[] Supplementary(int editorial, string lang)
    {
        var b = new List<byte> { 0x7F, 5, 0x06, (byte)(0x80 | (editorial << 2) | 0x01) };
        b.AddRange(Encoding.ASCII.GetBytes(lang));
        return b.ToArray();
    }

    public static byte[] Es(byte type, int pid, params byte[][] descriptors)
    {
        var desc = descriptors.SelectMany(d => d).ToArray();
        var b = new List<byte>
        {
            type,
            (byte)(0xE0 | (pid >> 8)),
            (byte)pid,
            (byte)(0xF0 | (desc.Length >> 8)),
            (byte)desc.Length,
        };
        b.AddRange(desc);
        return b.ToArray();
    }

    public void AddPat()
    {
        var body = new byte[] { 0x00, 0x00, 0xE0, 0x10, 0x00, 0x01, (byte)(0xE0 | (PmtPid >> 8)), (byte)(PmtPid & 0xFF) };
        AddSection(0, Section(0x00, 0x0001, 0, body));
    }

    public void AddPmt(bool withScte = true)
    {
        var body = new List<byte>
        {
            (byte)(0xE0 | (VideoPidInPmt >> 8)),
            (byte)VideoPidInPmt,
            0xF0,
            0x00,
        };
        body.AddRange(Es(0x1B, VideoPidInPmt));
        if (IncludeAudioDescription)
        {
            body.AddRange(Es(0x03, AdPid, Iso639("deu", 3)));
        }
        body.AddRange(Es(0x03, Mp2Pid, Iso639("deu", 0)));
        body.AddRange(Es(0x06, TeletextPid, new byte[] { 0x56, 5, (byte)'d', (byte)'e', (byte)'u', 0x09, 0x00 }));
        body.AddRange(Es(0x06, Ac3Pid, new byte[] { 0x6A, 2, 0x80, 0x44 }, Iso639("deu", 0)));
        if (withScte)
        {
            body.AddRange(Es(0x86, Scte35Pid));
        }

        body.AddRange(Es(0x03, CleanPid, Iso639("nar", 0), Supplementary(2, "deu")));
        AddSection(PmtPid, Section(0x02, 0x0001, PmtVersion, body.ToArray()));
    }

    public void AddNull()
    {
        var p = new byte[188];
        Array.Fill(p, (byte)0xFF);
        p[0] = 0x47;
        p[1] = 0x1F;
        p[2] = 0xFF;
        p[3] = 0x10;
        Packets.Add(p);
    }

    public void AddVideoFrame(bool keyframe, bool randomAccessFlag, int size = 900, long? pts = null, long? pcr = null)
    {
        var es = new List<byte> { 0, 0, 0, 1, 0x09, 0xF0 }; // AUD
        if (keyframe)
        {
            es.AddRange(new byte[] { 0, 0, 0, 1 });
            es.AddRange(H264Sps1080i);
            es.AddRange(new byte[] { 0, 0, 0, 1, 0x68, 0xEE, 0x3C, 0x80 }); // PPS
            es.AddRange(new byte[] { 0, 0, 1, 0x65 }); // IDR slice
        }
        else
        {
            es.AddRange(new byte[] { 0, 0, 1, 0x41 }); // non-IDR slice
        }

        while (es.Count < size)
        {
            es.Add(0x5A);
        }

        AddPes(VideoPid, 0xE0, es.ToArray(), randomAccessFlag, pts, pcr);
    }

    public void AddAudioFrame(int pid, int size = 400)
    {
        var es = Enumerable.Repeat((byte)0x33, size).ToArray();
        AddPes(pid, 0xC0, es, false);
    }

    public void AddPes(int pid, byte streamId, byte[] es, bool randomAccessFlag, long? pts = null, long? pcr = null)
    {
        var pes = new List<byte> { 0, 0, 1, streamId, 0, 0, 0x80 };
        if (pts is long t)
        {
            pes.Add(0x80);
            pes.Add(5);
            pes.AddRange(EncodeTimestamp(0x20, t));
        }
        else
        {
            pes.Add(0x00);
            pes.Add(0x00);
        }

        pes.AddRange(es);
        var data = pes.ToArray();
        int offset = 0;
        bool first = true;
        while (offset < data.Length)
        {
            var p = new byte[188];
            p[0] = 0x47;
            p[1] = (byte)((first ? 0x40 : 0) | (pid >> 8));
            p[2] = (byte)pid;
            int cc = NextCc(pid);
            int remaining = data.Length - offset;
            bool withPcr = first && pcr is not null;
            bool withRa = first && randomAccessFlag;
            int minAf = withPcr ? 7 : (withRa ? 1 : 0);
            bool needAf = minAf > 0 || remaining < 184;
            int pos = 4;
            if (needAf)
            {
                int afLength = remaining < 183 - minAf ? 183 - remaining : minAf; // bytes after the length byte
                p[3] = (byte)(0x30 | cc);
                p[4] = (byte)afLength;
                if (afLength > 0)
                {
                    p[5] = (byte)((withRa ? 0x40 : 0x00) | (withPcr ? 0x10 : 0x00));
                    for (int i = 6; i < 5 + afLength; i++)
                    {
                        p[i] = 0xFF;
                    }

                    if (withPcr)
                    {
                        long b = pcr!.Value;
                        p[6] = (byte)(b >> 25);
                        p[7] = (byte)(b >> 17);
                        p[8] = (byte)(b >> 9);
                        p[9] = (byte)(b >> 1);
                        p[10] = (byte)(((b & 1) << 7) | 0x7E);
                        p[11] = 0;
                    }
                }

                pos = 5 + afLength;
            }
            else
            {
                p[3] = (byte)(0x10 | cc);
            }

            int n = Math.Min(188 - pos, remaining);
            Array.Copy(data, offset, p, pos, n);
            offset += n;
            first = false;
            Packets.Add(p);
        }
    }

    public static byte[] EncodeTimestamp(int prefix, long value)
        => new[]
        {
            (byte)(prefix | (int)((value >> 29) & 0x0E) | 0x01),
            (byte)(value >> 22),
            (byte)(((value >> 14) & 0xFE) | 0x01),
            (byte)(value >> 7),
            (byte)(((value << 1) & 0xFE) | 0x01),
        };

    public static long DecodeTimestamp(ReadOnlySpan<byte> b)
        => (((long)(b[0] >> 1) & 0x07) << 30) | ((long)b[1] << 22) | (((long)b[2] >> 1) << 15) | ((long)b[3] << 7) | ((long)b[4] >> 1);

    /// <summary>
    /// A stream with PCR, PTS and a key frame every <paramref name="gop"/> frames at 25 fps. <see cref="FrameStarts"/>
    /// holds the index of the first packet of every frame.
    /// </summary>
    public static TsTestStream Timed(int frames, int gop, long startPts)
    {
        var s = new TsTestStream { IncludeAudioDescription = false };
        for (int f = 0; f < frames; f++)
        {
            s.FrameStarts.Add(s.Packets.Count);
            if (f % 4 == 0)
            {
                s.AddPat();
                s.AddPmt(withScte: false);
            }

            long pts = startPts + (f * 3600L);
            bool key = f % gop == 0;
            s.AddVideoFrame(key, key, pts: pts, pcr: pts - 45000);
            s.AddPes(Mp2Pid, 0xC0, Enumerable.Repeat((byte)0x33, 400).ToArray(), false, pts);
            s.AddPes(Ac3Pid, 0xBD, Enumerable.Repeat((byte)0x44, 300).ToArray(), false, pts);
        }

        return s;
    }

    public List<int> FrameStarts { get; } = new();

    /// <summary>
    /// A typical stream: PAT/PMT, then frames with a key frame every <paramref name="gop"/> frames and audio in between.
    /// </summary>
    public static TsTestStream Typical(int frames, int gop = 12, bool randomAccessFlag = true, int firstKeyframe = 3, bool withScte = true)
    {
        var s = new TsTestStream();
        for (int f = 0; f < frames; f++)
        {
            if (f % 4 == 0)
            {
                s.AddPat();
                s.AddPmt(withScte);
            }

            bool key = f >= firstKeyframe && (f - firstKeyframe) % gop == 0;
            s.AddVideoFrame(key, key && randomAccessFlag);
            s.AddAudioFrame(Mp2Pid);
            s.AddAudioFrame(Ac3Pid, 300);
            s.AddAudioFrame(AdPid, 200);
            s.AddAudioFrame(CleanPid, 200);
            s.AddPes(TeletextPid, 0xBD, new byte[100], false);
            if (withScte)
            {
                s.AddPes(Scte35Pid, 0xFC, new byte[20], false);
            }

            s.AddNull();
        }

        return s;
    }

    public byte[] ToBytes() => Packets.SelectMany(p => p).ToArray();

    /// <summary>
    /// Splits the stream into datagrams of seven packets, like Init7's multicast.
    /// </summary>
    public IEnumerable<byte[]> Datagrams()
    {
        for (int i = 0; i < Packets.Count; i += 7)
        {
            yield return Packets.Skip(i).Take(7).SelectMany(p => p).ToArray();
        }
    }

    private void AddSection(int pid, byte[] section)
    {
        var p = new byte[188];
        Array.Fill(p, (byte)0xFF);
        p[0] = 0x47;
        p[1] = (byte)(0x40 | (pid >> 8));
        p[2] = (byte)pid;
        p[3] = (byte)(0x10 | NextCc(pid));
        p[4] = 0;
        Array.Copy(section, 0, p, 5, section.Length);
        Packets.Add(p);
    }

    private int NextCc(int pid)
    {
        _cc.TryGetValue(pid, out int cc);
        _cc[pid] = (cc + 1) & 0x0F;
        return cc;
    }
}

/// <summary>
/// Collects processor output.
/// </summary>
internal sealed class CollectingSink : ITsSink
{
    public List<byte[]> Packets { get; } = new();

    public List<long> RandomAccess { get; } = new();

    public long Position { get; private set; }

    public void Write(ReadOnlySpan<byte> packet)
    {
        Packets.Add(packet.ToArray());
        Position += packet.Length;
    }

    public void MarkRandomAccess(long position) => RandomAccess.Add(position);

    public static int Pid(byte[] p) => ((p[1] & 0x1F) << 8) | p[2];

    public static bool Pusi(byte[] p) => (p[1] & 0x40) != 0;

    public PmtInfo? FirstPmt()
    {
        var assembler = new PsiSectionAssembler();
        var sections = new List<byte[]>();
        foreach (var p in Packets.Where(p => Pid(p) == TsTestStream.PmtPid))
        {
            int afc = (p[3] >> 4) & 3;
            int offset = (afc & 2) != 0 ? 5 + p[4] : 4;
            assembler.Push(Pusi(p), p.AsSpan(offset), sections);
            if (sections.Count > 0)
            {
                return PmtParser.ParsePmt(sections[0]);
            }
        }

        return null;
    }
}
