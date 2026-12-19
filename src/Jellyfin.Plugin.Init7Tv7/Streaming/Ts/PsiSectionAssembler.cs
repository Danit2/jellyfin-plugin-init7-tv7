using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.Init7Tv7.Streaming.Ts;

/// <summary>
/// Reassembles PSI sections (PAT, PMT, ...) of one PID from TS packet payloads.
/// Handles pointer fields, sections spanning several packets and several sections in one packet.
/// </summary>
public sealed class PsiSectionAssembler
{
    private const int MaxSectionLength = 4096;

    private readonly byte[] _buffer = new byte[MaxSectionLength + 188];
    private int _length;
    private bool _active;

    /// <summary>
    /// Feeds the payload of one TS packet. Completed sections with a valid CRC are added to <paramref name="sections"/>.
    /// </summary>
    /// <param name="payloadUnitStart">Whether payload_unit_start_indicator is set.</param>
    /// <param name="payload">The packet payload (after the adaptation field).</param>
    /// <param name="sections">Receives complete, CRC-checked sections.</param>
    public void Push(bool payloadUnitStart, ReadOnlySpan<byte> payload, List<byte[]> sections)
    {
        if (payload.IsEmpty)
        {
            return;
        }

        if (payloadUnitStart)
        {
            int pointer = payload[0];
            if (1 + pointer > payload.Length)
            {
                Reset();
                return;
            }

            // Bytes before the pointer finish the section that was in progress.
            if (_active && pointer > 0)
            {
                Append(payload.Slice(1, pointer));
                Extract(sections, stopAtStuffing: false);
            }

            Reset();
            _active = true;
            Append(payload.Slice(1 + pointer));
            Extract(sections, stopAtStuffing: true);
            return;
        }

        if (!_active)
        {
            return;
        }

        Append(payload);
        Extract(sections, stopAtStuffing: true);
    }

    /// <summary>
    /// Drops any partial section, e.g. after a continuity error.
    /// </summary>
    public void Reset()
    {
        _length = 0;
        _active = false;
    }

    private void Append(ReadOnlySpan<byte> data)
    {
        if (_length + data.Length > _buffer.Length)
        {
            Reset();
            return;
        }

        data.CopyTo(_buffer.AsSpan(_length));
        _length += data.Length;
    }

    private void Extract(List<byte[]> sections, bool stopAtStuffing)
    {
        int pos = 0;
        while (_active)
        {
            int remaining = _length - pos;
            if (remaining <= 0)
            {
                break;
            }

            if (stopAtStuffing && _buffer[pos] == 0xFF)
            {
                // Rest of the packet is stuffing; no further section starts here.
                _length = 0;
                _active = false;
                return;
            }

            if (remaining < 3)
            {
                break;
            }

            int sectionLength = ((_buffer[pos + 1] & 0x0F) << 8) | _buffer[pos + 2];
            int total = 3 + sectionLength;
            if (total > MaxSectionLength)
            {
                Reset();
                return;
            }

            if (remaining < total)
            {
                break;
            }

            var section = _buffer.AsSpan(pos, total);
            if (Crc32Mpeg.IsValidSection(section))
            {
                sections.Add(section.ToArray());
            }

            pos += total;
        }

        if (pos > 0)
        {
            int left = _length - pos;
            if (left > 0)
            {
                Buffer.BlockCopy(_buffer, pos, _buffer, 0, left);
            }

            _length = Math.Max(0, left);
        }
    }
}
