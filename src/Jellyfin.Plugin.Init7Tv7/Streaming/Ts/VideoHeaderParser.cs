using System;
using System.Collections.Generic;
using System.Globalization;

namespace Jellyfin.Plugin.Init7Tv7.Streaming.Ts;

/// <summary>
/// Resolution and scan type of a video stream, read from its sequence header. Part of the media info cache key,
/// so a channel that changes its picture format is probed again.
/// </summary>
/// <param name="Codec">The codec.</param>
/// <param name="Width">The width in pixels.</param>
/// <param name="Height">The height in pixels.</param>
/// <param name="Interlaced">Whether the stream may be interlaced.</param>
public sealed record VideoFingerprint(string Codec, int Width, int Height, bool Interlaced)
{
    /// <inheritdoc />
    public override string ToString()
        => string.Create(CultureInfo.InvariantCulture, $"{Codec}:{Width}x{Height}{(Interlaced ? "i" : "p")}");
}

/// <summary>
/// Minimal parsers for H.264 and HEVC sequence parameter sets and MPEG-2 sequence headers.
/// </summary>
public static class VideoHeaderParser
{
    /// <summary>
    /// Looks for a sequence header in elementary stream bytes of a key frame.
    /// </summary>
    /// <param name="codec">The codec (h264, hevc, mpeg2video).</param>
    /// <param name="es">Elementary stream bytes (PES payload).</param>
    /// <returns>The fingerprint, or null if none was found.</returns>
    public static VideoFingerprint? TryParse(string codec, ReadOnlySpan<byte> es)
    {
        try
        {
            foreach (var (start, end) in FindNalUnits(es))
            {
                var nal = es.Slice(start, end - start);
                if (nal.IsEmpty)
                {
                    continue;
                }

                switch (codec)
                {
                    case "h264":
                        if ((nal[0] & 0x1F) == 7)
                        {
                            return ParseH264Sps(Unescape(nal.Slice(1)));
                        }

                        break;
                    case "hevc":
                        if (nal.Length > 2 && ((nal[0] >> 1) & 0x3F) == 33)
                        {
                            return ParseHevcSps(Unescape(nal.Slice(2)));
                        }

                        break;
                    case "mpeg2video":
                        if (nal[0] == 0xB3)
                        {
                            return ParseMpeg2(es.Slice(start), es);
                        }

                        break;
                }
            }
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentOutOfRangeException or InvalidOperationException)
        {
            return null;
        }

        return null;
    }

    /// <summary>
    /// Finds NAL units / start-code delimited units. Each tuple is the range after the start code.
    /// </summary>
    /// <param name="data">The bytes.</param>
    /// <returns>Start (inclusive) and end (exclusive) offsets.</returns>
    public static List<(int Start, int End)> FindNalUnits(ReadOnlySpan<byte> data)
    {
        var starts = new List<int>();
        for (int i = 0; i + 3 <= data.Length; i++)
        {
            if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1)
            {
                starts.Add(i + 3);
                i += 2;
            }
        }

        var result = new List<(int, int)>(starts.Count);
        for (int k = 0; k < starts.Count; k++)
        {
            int end = k + 1 < starts.Count ? starts[k + 1] - 3 : data.Length;
            // Trailing zero of a 4-byte start code belongs to the next start code.
            while (end > starts[k] && data[end - 1] == 0)
            {
                end--;
            }

            result.Add((starts[k], end));
        }

        return result;
    }

    private static byte[] Unescape(ReadOnlySpan<byte> nal)
    {
        var output = new byte[nal.Length];
        int n = 0;
        int zeros = 0;
        foreach (var b in nal)
        {
            if (zeros >= 2 && b == 0x03)
            {
                zeros = 0;
                continue;
            }

            output[n++] = b;
            zeros = b == 0 ? zeros + 1 : 0;
        }

        Array.Resize(ref output, n);
        return output;
    }

    private static VideoFingerprint? ParseH264Sps(byte[] d)
    {
        var r = new BitReader(d);
        int profile = r.ReadBits(8);
        r.ReadBits(8); // constraint flags
        r.ReadBits(8); // level
        r.ReadUe(); // sps id
        int chroma = 1;
        if (profile is 100 or 110 or 122 or 244 or 44 or 83 or 86 or 118 or 128 or 138 or 139 or 134 or 135)
        {
            chroma = r.ReadUe();
            if (chroma == 3)
            {
                r.ReadBits(1);
            }

            r.ReadUe(); // bit depth luma
            r.ReadUe(); // bit depth chroma
            r.ReadBits(1); // qpprime
            if (r.ReadBits(1) == 1)
            {
                int lists = chroma == 3 ? 12 : 8;
                for (int i = 0; i < lists; i++)
                {
                    if (r.ReadBits(1) == 1)
                    {
                        SkipScalingList(r, i < 6 ? 16 : 64);
                    }
                }
            }
        }

        r.ReadUe(); // log2_max_frame_num_minus4
        int pocType = r.ReadUe();
        if (pocType == 0)
        {
            r.ReadUe();
        }
        else if (pocType == 1)
        {
            r.ReadBits(1);
            r.ReadSe();
            r.ReadSe();
            int n = r.ReadUe();
            for (int i = 0; i < n; i++)
            {
                r.ReadSe();
            }
        }

        r.ReadUe(); // max_num_ref_frames
        r.ReadBits(1); // gaps
        int widthMbs = r.ReadUe() + 1;
        int heightMapUnits = r.ReadUe() + 1;
        bool frameMbsOnly = r.ReadBits(1) == 1;
        if (!frameMbsOnly)
        {
            r.ReadBits(1); // mb_adaptive_frame_field
        }

        r.ReadBits(1); // direct_8x8_inference
        int cropLeft = 0, cropRight = 0, cropTop = 0, cropBottom = 0;
        if (r.ReadBits(1) == 1)
        {
            cropLeft = r.ReadUe();
            cropRight = r.ReadUe();
            cropTop = r.ReadUe();
            cropBottom = r.ReadUe();
        }

        int cropUnitX = chroma is 1 or 2 ? 2 : 1;
        int cropUnitY = (chroma == 1 ? 2 : 1) * (frameMbsOnly ? 1 : 2);
        int width = (widthMbs * 16) - (cropUnitX * (cropLeft + cropRight));
        int height = ((frameMbsOnly ? 1 : 2) * heightMapUnits * 16) - (cropUnitY * (cropTop + cropBottom));
        return width > 0 && height > 0 ? new VideoFingerprint("h264", width, height, !frameMbsOnly) : null;
    }

    private static void SkipScalingList(BitReader r, int size)
    {
        int last = 8, next = 8;
        for (int j = 0; j < size; j++)
        {
            if (next != 0)
            {
                int delta = r.ReadSe();
                next = (last + delta + 256) % 256;
            }

            last = next == 0 ? last : next;
        }
    }

    private static VideoFingerprint? ParseHevcSps(byte[] d)
    {
        var r = new BitReader(d);
        r.ReadBits(4); // vps id
        int maxSubLayersMinus1 = r.ReadBits(3);
        r.ReadBits(1); // temporal id nesting

        // profile_tier_level(1, maxSubLayersMinus1)
        r.ReadBits(2 + 1 + 5); // profile space, tier, profile idc
        r.ReadBits(32); // compatibility flags
        bool progressiveSource = r.ReadBits(1) == 1;
        bool interlacedSource = r.ReadBits(1) == 1;
        r.ReadBits(1); // non packed
        r.ReadBits(1); // frame only
        r.ReadBits(32); // 43 reserved bits + 1 flag = 44 bits
        r.ReadBits(12);
        r.ReadBits(8); // level idc

        var profilePresent = new bool[maxSubLayersMinus1];
        var levelPresent = new bool[maxSubLayersMinus1];
        for (int i = 0; i < maxSubLayersMinus1; i++)
        {
            profilePresent[i] = r.ReadBits(1) == 1;
            levelPresent[i] = r.ReadBits(1) == 1;
        }

        if (maxSubLayersMinus1 > 0)
        {
            for (int i = maxSubLayersMinus1; i < 8; i++)
            {
                r.ReadBits(2);
            }
        }

        for (int i = 0; i < maxSubLayersMinus1; i++)
        {
            if (profilePresent[i])
            {
                r.ReadBits(32);
                r.ReadBits(32);
                r.ReadBits(24);
            }

            if (levelPresent[i])
            {
                r.ReadBits(8);
            }
        }

        r.ReadUe(); // sps id
        int chroma = r.ReadUe();
        if (chroma == 3)
        {
            r.ReadBits(1);
        }

        int width = r.ReadUe();
        int height = r.ReadUe();
        if (r.ReadBits(1) == 1)
        {
            int subWidth = chroma is 1 or 2 ? 2 : 1;
            int subHeight = chroma == 1 ? 2 : 1;
            int left = r.ReadUe(), right = r.ReadUe(), top = r.ReadUe(), bottom = r.ReadUe();
            width -= subWidth * (left + right);
            height -= subHeight * (top + bottom);
        }

        bool interlaced = interlacedSource && !progressiveSource;
        return width > 0 && height > 0 ? new VideoFingerprint("hevc", width, height, interlaced) : null;
    }

    private static VideoFingerprint? ParseMpeg2(ReadOnlySpan<byte> fromHeader, ReadOnlySpan<byte> all)
    {
        if (fromHeader.Length < 4)
        {
            return null;
        }

        // fromHeader starts at 0xB3
        int width = (fromHeader[1] << 4) | (fromHeader[2] >> 4);
        int height = ((fromHeader[2] & 0x0F) << 8) | fromHeader[3];
        bool interlaced = true;
        foreach (var (start, end) in FindNalUnits(all))
        {
            // sequence_extension: 0xB5 with extension id 1, progressive_sequence is bit 3 of byte 2
            if (end - start >= 3 && all[start] == 0xB5 && (all[start + 1] >> 4) == 1)
            {
                interlaced = (all[start + 2] & 0x08) == 0;
                break;
            }
        }

        return width > 0 && height > 0 ? new VideoFingerprint("mpeg2video", width, height, interlaced) : null;
    }

    private sealed class BitReader
    {
        private readonly byte[] _data;
        private int _bit;

        public BitReader(byte[] data) => _data = data;

        public int ReadBits(int count)
        {
            int value = 0;
            for (int i = 0; i < count; i++)
            {
                int byteIndex = _bit >> 3;
                if (byteIndex >= _data.Length)
                {
                    throw new InvalidOperationException("End of data");
                }

                value = (value << 1) | ((_data[byteIndex] >> (7 - (_bit & 7))) & 1);
                _bit++;
            }

            return value;
        }

        public int ReadUe()
        {
            int zeros = 0;
            while (ReadBits(1) == 0)
            {
                zeros++;
                if (zeros > 31)
                {
                    throw new InvalidOperationException("Invalid Exp-Golomb code");
                }
            }

            return zeros == 0 ? 0 : (int)((1u << zeros) - 1 + (uint)ReadBits(zeros));
        }

        public int ReadSe()
        {
            int k = ReadUe();
            return (k & 1) == 1 ? (k + 1) / 2 : -(k / 2);
        }
    }
}
