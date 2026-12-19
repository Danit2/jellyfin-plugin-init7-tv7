using System;
using System.Collections.Generic;
using System.Threading;

namespace Jellyfin.Plugin.Init7Tv7.Streaming.Ts;

/// <summary>
/// Receives the processed transport stream.
/// </summary>
public interface ITsSink
{
    /// <summary>Gets the number of bytes written so far.</summary>
    long Position { get; }

    /// <summary>
    /// Writes one 188-byte TS packet.
    /// </summary>
    /// <param name="packet">The packet.</param>
    void Write(ReadOnlySpan<byte> packet);

    /// <summary>
    /// Marks a position where a consumer can start: a PAT and PMT followed by a key frame.
    /// </summary>
    /// <param name="position">The stream position.</param>
    void MarkRandomAccess(long position);
}

/// <summary>
/// Options of the TS processor.
/// </summary>
public sealed class TsProcessorOptions
{
    /// <summary>Gets or sets the layout options.</summary>
    public TsLayoutOptions Layout { get; set; } = new();

    /// <summary>Gets or sets a value indicating whether output starts at a key frame (with PAT and PMT before it).</summary>
    public bool StartAtKeyframe { get; set; } = true;

    /// <summary>Gets or sets how long to wait for a key frame after the PMT before starting anyway, in milliseconds.</summary>
    public int StartTimeoutMs { get; set; } = 3000;

    /// <summary>Gets or sets a value indicating whether a PAT and PMT are written right before every key frame.</summary>
    public bool InjectPsiAtKeyframes { get; set; } = true;

    /// <summary>Gets or sets how often the video sequence header is read again, in milliseconds.</summary>
    public int FingerprintIntervalMs { get; set; } = 30000;
}

/// <summary>
/// Counters of a TS processor. Written by the receiving thread only.
/// </summary>
public sealed class TsStats
{
#pragma warning disable SA1401 // Fields should be private
#pragma warning disable CA1051 // Do not declare visible instance fields
    /// <summary>Input packets.</summary>
    public long Packets;

    /// <summary>Packets written to the output.</summary>
    public long OutputPackets;

    /// <summary>Continuity counter errors on forwarded PIDs (lost packets).</summary>
    public long ContinuityErrors;

    /// <summary>Packets with transport_error_indicator set.</summary>
    public long TransportErrors;

    /// <summary>Duplicate packets.</summary>
    public long DuplicatePackets;

    /// <summary>Null packets removed.</summary>
    public long NullPackets;

    /// <summary>Packets of PIDs that are not forwarded.</summary>
    public long DroppedPackets;

    /// <summary>Times the sync byte was lost.</summary>
    public long SyncLoss;

    /// <summary>Random access points marked.</summary>
    public long Keyframes;

    /// <summary>Times the stream layout had to change.</summary>
    public long LayoutChanges;
#pragma warning restore CA1051
#pragma warning restore SA1401
}

/// <summary>
/// Cleans a live MPEG-TS stream for Jellyfin: removes null and data packets, writes its own PAT and a PMT
/// listing only video, audio and subtitles in a fixed order, checks continuity counters, starts the output
/// at a key frame and marks every key frame as a place where a new consumer can join.
/// </summary>
public sealed class TsStreamProcessor
{
    /// <summary>Size of a TS packet.</summary>
    public const int PacketSize = 188;

    private const int NullPid = 0x1FFF;
    private const int MaxPendingPackets = 6;
    private const int SniffLimit = 32 * 1024;

    private readonly TsProcessorOptions _options;
    private readonly ITsSink _sink;
    private readonly Func<long> _clockMs;

    private readonly byte[] _partial = new byte[PacketSize];
    private readonly sbyte[] _lastCc = new sbyte[8192];
    private readonly bool[] _forward = new bool[8192];
    private readonly PsiSectionAssembler _patAssembler = new();
    private readonly PsiSectionAssembler _pmtAssembler = new();
    private readonly List<byte[]> _sections = new();
    private readonly List<byte[]> _pending = new();
    private readonly byte[] _sniff = new byte[SniffLimit];

    private int _partialLength;
    private int _pmtPid = -1;
    private int _programNumber = -1;
    private byte[]? _patSection;
    private byte[]? _pmtSection;
    private int _patCc;
    private int _pmtCc;
    private int _outPmtVersion = -1;
    private PmtLayout? _layout;
    private int _videoPid = -1;
    private int _videoCodec;
    private bool _started;
    private long _layoutReadyAt = -1;
    private long _lastPsiPos = -1;
    private long _lastRaPos = -1;
    private int _scanPacketsLeft;
    private long _scanCandidate = -1;
    private bool _pendingActive;
    private int _sniffLength = -1;
    private long _nextFingerprintAt;
    private VideoFingerprint? _fingerprint;
    private int _layoutGeneration;

    /// <summary>
    /// Initializes a new instance of the <see cref="TsStreamProcessor"/> class.
    /// </summary>
    /// <param name="sink">Receives the output packets.</param>
    /// <param name="options">The options.</param>
    /// <param name="clockMs">Clock in milliseconds; defaults to <see cref="Environment.TickCount64"/>.</param>
    public TsStreamProcessor(ITsSink sink, TsProcessorOptions options, Func<long>? clockMs = null)
    {
        _sink = sink;
        _options = options;
        _clockMs = clockMs ?? (() => Environment.TickCount64);
        Array.Fill(_lastCc, (sbyte)-1);
    }

    /// <summary>Raised once, when the output starts.</summary>
    public event EventHandler? Started;

    /// <summary>Raised when the layout changed after the start (new stream indexes).</summary>
    public event EventHandler? LayoutChanged;

    /// <summary>Gets the counters.</summary>
    public TsStats Stats { get; } = new();

    /// <summary>Gets a value indicating whether the output has started.</summary>
    public bool HasStarted => Volatile.Read(ref _started);

    /// <summary>Gets the current layout, once the first PMT was seen.</summary>
    public PmtLayout? Layout => Volatile.Read(ref _layout);

    /// <summary>Gets the video fingerprint, once a sequence header was read.</summary>
    public VideoFingerprint? Fingerprint => Volatile.Read(ref _fingerprint);

    /// <summary>Gets the number of layout changes after the first layout.</summary>
    public int LayoutGeneration => Volatile.Read(ref _layoutGeneration);

    /// <summary>
    /// Processes received bytes (one UDP datagram, RTP or raw TS).
    /// </summary>
    /// <param name="data">The bytes.</param>
    public void Process(ReadOnlySpan<byte> data)
    {
        if (_partialLength == 0)
        {
            data = StripRtp(data);
        }

        if (_partialLength > 0)
        {
            int need = PacketSize - _partialLength;
            if (data.Length < need)
            {
                data.CopyTo(_partial.AsSpan(_partialLength));
                _partialLength += data.Length;
                return;
            }

            data.Slice(0, need).CopyTo(_partial.AsSpan(_partialLength));
            _partialLength = 0;
            ProcessPacket(_partial);
            data = data.Slice(need);
        }

        int i = 0;
        while (data.Length - i >= PacketSize)
        {
            if (data[i] != 0x47 || (data.Length - i >= 2 * PacketSize && data[i + PacketSize] != 0x47))
            {
                // Lost sync: look for a sync byte that is followed by another one a packet later.
                Stats.SyncLoss++;
                int next = i + 1;
                while (next < data.Length && (data[next] != 0x47 || (next + PacketSize < data.Length && data[next + PacketSize] != 0x47)))
                {
                    next++;
                }

                if (next >= data.Length)
                {
                    return;
                }

                i = next;
                continue;
            }

            ProcessPacket(data.Slice(i, PacketSize));
            i += PacketSize;
        }

        int rest = data.Length - i;
        if (rest > 0 && data[i] == 0x47)
        {
            data.Slice(i).CopyTo(_partial);
            _partialLength = rest;
        }
    }

    private static ReadOnlySpan<byte> StripRtp(ReadOnlySpan<byte> data)
    {
        if (data.Length < 12 || data[0] == 0x47 || (data[0] & 0xC0) != 0x80)
        {
            return data;
        }

        int header = 12 + (4 * (data[0] & 0x0F));
        if ((data[0] & 0x10) != 0 && data.Length >= header + 4)
        {
            header += 4 + (4 * ((data[header + 2] << 8) | data[header + 3]));
        }

        int end = data.Length;
        if ((data[0] & 0x20) != 0)
        {
            end -= data[^1];
        }

        // Only treat it as RTP if the payload is whole TS packets.
        if (header < end && data[header] == 0x47 && (end - header) % PacketSize == 0)
        {
            return data.Slice(header, end - header);
        }

        return data;
    }

    private void ProcessPacket(ReadOnlySpan<byte> p)
    {
        Stats.Packets++;
        if ((p[1] & 0x80) != 0)
        {
            Stats.TransportErrors++;
            return;
        }

        int pid = ((p[1] & 0x1F) << 8) | p[2];
        if (pid == NullPid)
        {
            Stats.NullPackets++;
            return;
        }

        bool pusi = (p[1] & 0x40) != 0;
        int afc = (p[3] >> 4) & 0x03;
        if (afc == 0)
        {
            return;
        }

        int payloadOffset = 4;
        bool discontinuity = false;
        bool randomAccess = false;
        if ((afc & 0x02) != 0)
        {
            int afLength = p[4];
            if (afLength > 183)
            {
                return;
            }

            if (afLength > 0)
            {
                discontinuity = (p[5] & 0x80) != 0;
                randomAccess = (p[5] & 0x40) != 0;
            }

            payloadOffset = 5 + afLength;
        }

        bool tracked = _forward[pid] || pid == 0 || pid == _pmtPid;
        if ((afc & 0x01) != 0)
        {
            int cc = p[3] & 0x0F;
            int last = _lastCc[pid];
            if (last >= 0 && !discontinuity)
            {
                if (cc == last)
                {
                    Stats.DuplicatePackets++;
                    return;
                }

                if (cc != ((last + 1) & 0x0F) && tracked)
                {
                    Stats.ContinuityErrors++;
                    if (pid == 0)
                    {
                        _patAssembler.Reset();
                    }
                    else if (pid == _pmtPid)
                    {
                        _pmtAssembler.Reset();
                    }
                }
            }

            _lastCc[pid] = (sbyte)cc;
        }

        var payload = (afc & 0x01) != 0 && payloadOffset < PacketSize ? p.Slice(payloadOffset) : ReadOnlySpan<byte>.Empty;

        if (pid == 0)
        {
            HandlePat(pusi, payload);
            return;
        }

        if (pid == _pmtPid)
        {
            HandlePmt(pusi, payload);
            return;
        }

        if (!_forward[pid])
        {
            Stats.DroppedPackets++;
            return;
        }

        if (pid == _videoPid)
        {
            HandleVideo(p, pusi, randomAccess, payload);
            return;
        }

        if (_started)
        {
            Write(p);
        }
    }

    private void HandlePat(bool pusi, ReadOnlySpan<byte> payload)
    {
        _sections.Clear();
        _patAssembler.Push(pusi, payload, _sections);
        foreach (var section in _sections)
        {
            if (!PmtParser.TryParsePat(section, out int tsId, out int programNumber, out int pmtPid))
            {
                continue;
            }

            if (pmtPid != _pmtPid || programNumber != _programNumber)
            {
                if (_pmtPid >= 0)
                {
                    // The multicast group carries a different program now; start over with its PMT.
                    Array.Clear(_forward);
                    Volatile.Write(ref _layout, null);
                    _videoPid = -1;
                    _pmtSection = null;
                }

                _pmtPid = pmtPid;
                _programNumber = programNumber;
                _pmtAssembler.Reset();
            }

            _patSection = PmtLayout.BuildPatSection(tsId, programNumber, pmtPid, 0);
        }
    }

    private void HandlePmt(bool pusi, ReadOnlySpan<byte> payload)
    {
        _sections.Clear();
        _pmtAssembler.Push(pusi, payload, _sections);
        foreach (var section in _sections)
        {
            var pmt = PmtParser.ParsePmt(section);
            if (pmt is null || pmt.ProgramNumber != _programNumber)
            {
                continue;
            }

            OnPmt(pmt);
        }
    }

    private void OnPmt(PmtInfo pmt)
    {
        var layout = _layout;
        if (layout is null)
        {
            _outPmtVersion = pmt.Version;
            SetLayout(PmtLayout.Create(pmt, _options.Layout));
        }
        else if (pmt.Version != layout.Source.Version && !layout.IsCompatibleWith(pmt))
        {
            _outPmtVersion = (_outPmtVersion + 1) & 0x1F;
            SetLayout(PmtLayout.Create(pmt, _options.Layout));
            Stats.LayoutChanges++;
            Interlocked.Increment(ref _layoutGeneration);
            Volatile.Write(ref _fingerprint, null);
            _nextFingerprintAt = 0;
            LayoutChanged?.Invoke(this, EventArgs.Empty);
        }

        if (!_started)
        {
            if (_videoPid < 0 || !_options.StartAtKeyframe)
            {
                // Radio, or start right away when key frame alignment is off.
                Start();
            }

            return;
        }

        EmitPsi();
    }

    private void SetLayout(PmtLayout layout)
    {
        Array.Clear(_forward);
        foreach (var s in layout.Ordered)
        {
            _forward[s.Pid] = true;
        }

        if (layout.Source.PcrPid is > 0 and < NullPid)
        {
            _forward[layout.Source.PcrPid] = true;
        }

        _videoPid = layout.VideoPid;
        _videoCodec = layout.VideoCodec switch
        {
            "h264" => 1,
            "hevc" => 2,
            "mpeg2video" => 3,
            _ => 0,
        };
        _pmtSection = layout.BuildSection(_outPmtVersion);
        if (_layoutReadyAt < 0)
        {
            _layoutReadyAt = _clockMs();
        }

        Volatile.Write(ref _layout, layout);
    }

    private void HandleVideo(ReadOnlySpan<byte> p, bool pusi, bool randomAccess, ReadOnlySpan<byte> payload)
    {
        if (pusi)
        {
            FinishSniff();
            _scanPacketsLeft = 0;
            bool keyframe = randomAccess || ContainsKeyframe(payload, pesStart: true);

            if (!_started)
            {
                if (keyframe || _clockMs() - _layoutReadyAt > _options.StartTimeoutMs)
                {
                    _pending.Clear();
                    _pendingActive = false;
                    Start();
                    Write(p);
                    if (keyframe)
                    {
                        BeginSniff(payload, pesStart: true);
                    }

                    return;
                }

                // No key frame in the first packet; keep a few packets in case it follows (SPS after a big SEI).
                _pending.Clear();
                _pending.Add(p.ToArray());
                _pendingActive = true;
                return;
            }

            if (keyframe)
            {
                MarkKeyframe();
                Write(p);
                BeginSniff(payload, pesStart: true);
                return;
            }

            _scanPacketsLeft = 3;
            _scanCandidate = _lastPsiPos;
            Write(p);
            return;
        }

        if (!_started)
        {
            if (!_pendingActive)
            {
                return;
            }

            _pending.Add(p.ToArray());
            if (ContainsKeyframe(payload, pesStart: false))
            {
                Start();
                foreach (var pending in _pending)
                {
                    Write(pending);
                }

                _pending.Clear();
                _pendingActive = false;
                BeginSniff(payload, pesStart: false);
            }
            else if (_pending.Count >= MaxPendingPackets)
            {
                _pending.Clear();
                _pendingActive = false;
            }

            return;
        }

        if (_scanPacketsLeft > 0)
        {
            _scanPacketsLeft--;
            if (ContainsKeyframe(payload, pesStart: false))
            {
                _scanPacketsLeft = 0;
                if (_scanCandidate >= 0 && _scanCandidate > _lastRaPos)
                {
                    MarkRandomAccess(_scanCandidate);
                }

                BeginSniff(payload, pesStart: false);
                Write(p);
                return;
            }
        }

        AppendSniff(payload);
        Write(p);
    }

    private void Start()
    {
        long position = _sink.Position;
        EmitPsi();
        MarkRandomAccess(position);
        Volatile.Write(ref _started, true);
        Started?.Invoke(this, EventArgs.Empty);
    }

    private void MarkKeyframe()
    {
        if (_options.InjectPsiAtKeyframes)
        {
            long position = _sink.Position;
            EmitPsi();
            MarkRandomAccess(position);
        }
        else if (_lastPsiPos >= 0 && _lastPsiPos > _lastRaPos)
        {
            MarkRandomAccess(_lastPsiPos);
        }
    }

    private void MarkRandomAccess(long position)
    {
        _lastRaPos = position;
        Stats.Keyframes++;
        _sink.MarkRandomAccess(position);
    }

    private void EmitPsi()
    {
        if (_patSection is null || _pmtSection is null)
        {
            return;
        }

        _lastPsiPos = _sink.Position;
        WriteSection(0, _patSection, ref _patCc);
        WriteSection(_pmtPid, _pmtSection, ref _pmtCc);
    }

    private void WriteSection(int pid, byte[] section, ref int cc)
    {
        Span<byte> packet = stackalloc byte[PacketSize];
        int offset = 0;
        bool first = true;
        while (offset < section.Length)
        {
            packet.Fill(0xFF);
            packet[0] = 0x47;
            packet[1] = (byte)((first ? 0x40 : 0x00) | ((pid >> 8) & 0x1F));
            packet[2] = (byte)pid;
            packet[3] = (byte)(0x10 | (cc & 0x0F));
            int start = 4;
            if (first)
            {
                packet[4] = 0x00; // pointer_field
                start = 5;
            }

            int n = Math.Min(PacketSize - start, section.Length - offset);
            section.AsSpan(offset, n).CopyTo(packet.Slice(start));
            offset += n;
            first = false;
            cc = (cc + 1) & 0x0F;
            Write(packet);
        }
    }

    private void Write(ReadOnlySpan<byte> packet)
    {
        Stats.OutputPackets++;
        _sink.Write(packet);
    }

    private bool ContainsKeyframe(ReadOnlySpan<byte> payload, bool pesStart)
    {
        var es = payload;
        if (pesStart)
        {
            if (payload.Length < 9 || payload[0] != 0 || payload[1] != 0 || payload[2] != 1)
            {
                return false;
            }

            int header = 9 + payload[8];
            if (header >= payload.Length)
            {
                return false;
            }

            es = payload.Slice(header);
        }

        for (int i = 0; i + 3 < es.Length; i++)
        {
            if (es[i] != 0 || es[i + 1] != 0 || es[i + 2] != 1)
            {
                continue;
            }

            byte b = es[i + 3];
            switch (_videoCodec)
            {
                case 1:
                    int h264 = b & 0x1F;
                    if (h264 is 5 or 7)
                    {
                        return true;
                    }

                    break;
                case 2:
                    int hevc = (b >> 1) & 0x3F;
                    if (hevc is (>= 16 and <= 21) or 32 or 33)
                    {
                        return true;
                    }

                    break;
                case 3:
                    if (b == 0xB3)
                    {
                        return true;
                    }

                    break;
            }

            i += 2;
        }

        return false;
    }

    private void BeginSniff(ReadOnlySpan<byte> payload, bool pesStart)
    {
        if (_videoCodec == 0 || (_fingerprint is not null && _clockMs() < _nextFingerprintAt))
        {
            return;
        }

        var es = payload;
        if (pesStart && payload.Length >= 9)
        {
            int header = 9 + payload[8];
            es = header < payload.Length ? payload.Slice(header) : ReadOnlySpan<byte>.Empty;
        }

        _sniffLength = 0;
        AppendSniff(es);
    }

    private void AppendSniff(ReadOnlySpan<byte> data)
    {
        if (_sniffLength < 0)
        {
            return;
        }

        int n = Math.Min(data.Length, SniffLimit - _sniffLength);
        data.Slice(0, n).CopyTo(_sniff.AsSpan(_sniffLength));
        _sniffLength += n;
        if (_sniffLength >= SniffLimit)
        {
            FinishSniff();
        }
    }

    private void FinishSniff()
    {
        if (_sniffLength <= 0)
        {
            _sniffLength = -1;
            return;
        }

        var codec = _videoCodec switch
        {
            1 => "h264",
            2 => "hevc",
            _ => "mpeg2video",
        };
        var fingerprint = VideoHeaderParser.TryParse(codec, _sniff.AsSpan(0, _sniffLength));
        _sniffLength = -1;
        if (fingerprint is not null)
        {
            Volatile.Write(ref _fingerprint, fingerprint);
            _nextFingerprintAt = _clockMs() + _options.FingerprintIntervalMs;
        }
    }
}
