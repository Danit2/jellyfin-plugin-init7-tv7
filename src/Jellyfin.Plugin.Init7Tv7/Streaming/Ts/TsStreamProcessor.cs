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

    /// <summary>
    /// Gets or sets a value indicating whether reception gaps are bridged: after a gap the timestamps of everything that
    /// follows are shifted back by the gap, so players see a stream that paused instead of one that jumped.
    /// </summary>
    public bool BridgeGaps { get; set; } = true;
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

    /// <summary>Reception gaps with lost data.</summary>
    public long Gaps;

    /// <summary>Milliseconds removed from the timeline to bridge gaps.</summary>
    public long BridgedMs;

    /// <summary>Packets dropped after a gap while waiting for the next key frame.</summary>
    public long GapDroppedPackets;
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
    private const long TimestampMask = (1L << 33) - 1;
    private const long MaxBridgeTicks = 90000L * 600; // ten minutes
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
    private readonly long[] _lastTimestamp = new long[8192];
    private readonly int[] _timestampStep = new int[8192];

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
    private long _timestampOffset;
    private bool _gapSuspected;
    private int _suspectPackets;
    private bool _resyncPending;
    private bool _offsetPending;
    private long _resyncSince;
    private int _currentPid;
    private bool _currentPusi;
    private int _currentPayloadOffset;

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
        Array.Fill(_lastTimestamp, -1L);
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

    /// <summary>Gets the current timestamp shift in 90 kHz ticks.</summary>
    public long TimestampOffset => _timestampOffset;

    /// <summary>
    /// Tells the processor that no data arrived for a while. Call it on the receiving thread, right before the
    /// datagram that ended the silence. If the continuity counters then show lost packets, the output resumes at
    /// the next key frame and, with <see cref="TsProcessorOptions.BridgeGaps"/>, the timeline is closed.
    /// A silence without lost packets (the receiving thread was only late) changes nothing.
    /// </summary>
    public void NotifySilence()
    {
        if (_started)
        {
            _gapSuspected = true;
            _suspectPackets = 0;
        }
    }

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
        bool continuityBreak = false;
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
                    continuityBreak = true;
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

        if (_started && !AfterGap(pid, pusi, randomAccess, (afc & 0x01) != 0, continuityBreak, payload))
        {
            return;
        }

        _currentPid = pid;
        _currentPusi = pusi;
        _currentPayloadOffset = payloadOffset;

        if (pid == _videoPid)
        {
            HandleVideo(p, pusi, randomAccess, payload);
            return;
        }

        if (_started)
        {
            WriteEs(p);
        }
    }

    /// <summary>
    /// Handles the packets right after a silence. Returns false for packets to drop.
    /// </summary>
    private bool AfterGap(int pid, bool pusi, bool randomAccess, bool hasPayload, bool continuityBreak, ReadOnlySpan<byte> payload)
    {
        if (_gapSuspected)
        {
            // Packets were lost if a continuity counter jumps or a timestamp jumps ahead. The counter alone can match
            // by chance (it only has 16 values), so the first timestamp of the main stream decides as well.
            bool lost = hasPayload && continuityBreak;
            bool intact = false;
            if (!lost && pusi)
            {
                long ts = PesTimestamp(payload);
                if (ts >= 0 && _lastTimestamp[pid] >= 0)
                {
                    long expected = (_lastTimestamp[pid] + _timestampStep[pid]) & TimestampMask;
                    long jump = SignedDiff((ts - _timestampOffset) & TimestampMask, expected);
                    if (jump is > 27000 or < -27000)
                    {
                        lost = true;
                    }
                    else if (pid == _videoPid || _videoPid < 0)
                    {
                        intact = true;
                    }
                }
            }

            if (lost)
            {
                _gapSuspected = false;
                Stats.Gaps++;
                _resyncPending = _videoPid >= 0;
                _offsetPending = _options.BridgeGaps;
                _resyncSince = _clockMs();
                _scanPacketsLeft = 0;
                _sniffLength = -1;
                _patAssembler.Reset();
                _pmtAssembler.Reset();
            }
            else if (intact || ++_suspectPackets > 5000)
            {
                _gapSuspected = false;
            }
        }

        if (!_resyncPending)
        {
            return true;
        }

        if (pid == _videoPid && pusi && (randomAccess || ContainsKeyframe(payload, pesStart: true)))
        {
            _resyncPending = false;
            return true;
        }

        if (_clockMs() - _resyncSince > _options.StartTimeoutMs)
        {
            _resyncPending = false;
            return true;
        }

        Stats.GapDroppedPackets++;
        return false;
    }

    /// <summary>
    /// Writes a packet of an elementary stream: shifts PCR, PTS and DTS by the bridged gaps and remembers the
    /// last timestamp of the stream.
    /// </summary>
    private void WriteEs(ReadOnlySpan<byte> p)
    {
        int pid = _currentPid;
        int payloadOffset = _currentPayloadOffset;
        long pts = -1;
        long dts = -1;
        int ptsAt = -1;
        int dtsAt = -1;
        if (_currentPusi && payloadOffset + 14 <= PacketSize && p[payloadOffset] == 0 && p[payloadOffset + 1] == 0 && p[payloadOffset + 2] == 1 && HasPesTimestamps(p[payloadOffset + 3]))
        {
            int flags = (p[payloadOffset + 7] >> 6) & 0x03;
            if (flags >= 2)
            {
                ptsAt = payloadOffset + 9;
                pts = ReadTimestamp(p.Slice(ptsAt));
                if (flags == 3 && payloadOffset + 19 <= PacketSize)
                {
                    dtsAt = payloadOffset + 14;
                    dts = ReadTimestamp(p.Slice(dtsAt));
                }
            }
        }

        long anchor = dts >= 0 ? dts : pts;
        if (_offsetPending && anchor >= 0 && _lastTimestamp[pid] >= 0)
        {
            // Close the timeline: this stream continues one step after its last timestamp before the gap.
            _offsetPending = false;
            long expected = (_lastTimestamp[pid] + _timestampStep[pid]) & TimestampMask;
            long current = (anchor - _timestampOffset) & TimestampMask;
            long extra = SignedDiff(current, expected);
            if (extra > 900 && extra < MaxBridgeTicks)
            {
                _timestampOffset = (_timestampOffset + extra) & TimestampMask;
                Stats.BridgedMs += extra / 90;
            }
        }

        bool hasPcr = (p[3] & 0x20) != 0 && p[4] >= 7 && (p[5] & 0x10) != 0;
        if (_timestampOffset == 0 || (ptsAt < 0 && !hasPcr))
        {
            Remember(pid, anchor);
            Write(p);
            return;
        }

        Span<byte> copy = stackalloc byte[PacketSize];
        p.CopyTo(copy);
        if (hasPcr)
        {
            long pcrBase = ((long)copy[6] << 25) | ((long)copy[7] << 17) | ((long)copy[8] << 9) | ((long)copy[9] << 1) | ((long)copy[10] >> 7);
            pcrBase = (pcrBase - _timestampOffset) & TimestampMask;
            copy[6] = (byte)(pcrBase >> 25);
            copy[7] = (byte)(pcrBase >> 17);
            copy[8] = (byte)(pcrBase >> 9);
            copy[9] = (byte)(pcrBase >> 1);
            copy[10] = (byte)((int)((pcrBase & 1) << 7) | (copy[10] & 0x7F));
        }

        if (ptsAt >= 0)
        {
            WriteTimestamp(copy.Slice(ptsAt), (pts - _timestampOffset) & TimestampMask);
        }

        if (dtsAt >= 0)
        {
            WriteTimestamp(copy.Slice(dtsAt), (dts - _timestampOffset) & TimestampMask);
        }

        Remember(pid, anchor);
        Write(copy);
    }

    private void Remember(int pid, long anchor)
    {
        if (anchor < 0)
        {
            return;
        }

        long shifted = (anchor - _timestampOffset) & TimestampMask;
        long last = _lastTimestamp[pid];
        if (last >= 0)
        {
            long step = SignedDiff(shifted, last);
            if (step is > 0 and < 90000)
            {
                _timestampStep[pid] = (int)step;
            }
        }

        _lastTimestamp[pid] = shifted;
    }

    /// <summary>
    /// Reads the DTS, or else the PTS, of a payload that starts a PES packet; -1 if there is none.
    /// </summary>
    private static long PesTimestamp(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 14 || payload[0] != 0 || payload[1] != 0 || payload[2] != 1 || !HasPesTimestamps(payload[3]))
        {
            return -1;
        }

        int flags = (payload[7] >> 6) & 0x03;
        if (flags == 3 && payload.Length >= 19)
        {
            return ReadTimestamp(payload.Slice(14));
        }

        return flags >= 2 ? ReadTimestamp(payload.Slice(9)) : -1;
    }

    private static bool HasPesTimestamps(byte streamId)
        => streamId is not (0xBC or 0xBE or 0xBF or 0xF0 or 0xF1 or 0xF2 or 0xF8 or 0xFF);

    private static long SignedDiff(long a, long b)
    {
        long d = (a - b) & TimestampMask;
        return d > (TimestampMask >> 1) ? d - (TimestampMask + 1) : d;
    }

    private static long ReadTimestamp(ReadOnlySpan<byte> b)
        => (((long)(b[0] >> 1) & 0x07) << 30) | ((long)b[1] << 22) | (((long)b[2] >> 1) << 15) | ((long)b[3] << 7) | ((long)b[4] >> 1);

    private static void WriteTimestamp(Span<byte> b, long value)
    {
        b[0] = (byte)((b[0] & 0xF0) | (int)((value >> 29) & 0x0E) | 0x01);
        b[1] = (byte)(value >> 22);
        b[2] = (byte)(((value >> 14) & 0xFE) | 0x01);
        b[3] = (byte)(value >> 7);
        b[4] = (byte)(((value << 1) & 0xFE) | 0x01);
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
                    WriteEs(p);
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
                WriteEs(p);
                BeginSniff(payload, pesStart: true);
                return;
            }

            _scanPacketsLeft = 3;
            _scanCandidate = _lastPsiPos;
            WriteEs(p);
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
                WriteEs(p);
                return;
            }
        }

        AppendSniff(payload);
        WriteEs(p);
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
