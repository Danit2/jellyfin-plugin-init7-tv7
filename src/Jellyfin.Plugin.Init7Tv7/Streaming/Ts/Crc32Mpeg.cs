using System;

namespace Jellyfin.Plugin.Init7Tv7.Streaming.Ts;

/// <summary>
/// CRC-32/MPEG-2 as used by MPEG-TS PSI sections (polynomial 0x04C11DB7, no reflection, no final XOR).
/// </summary>
public static class Crc32Mpeg
{
    private static readonly uint[] Table = BuildTable();

    /// <summary>
    /// Computes the CRC over <paramref name="data"/>.
    /// </summary>
    /// <param name="data">The bytes.</param>
    /// <returns>The CRC value.</returns>
    public static uint Compute(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (var b in data)
        {
            crc = (crc << 8) ^ Table[((crc >> 24) ^ b) & 0xFF];
        }

        return crc;
    }

    /// <summary>
    /// Checks a complete PSI section including its trailing CRC: the CRC over the whole section is zero when valid.
    /// </summary>
    /// <param name="section">The section from table_id up to and including the CRC.</param>
    /// <returns><c>true</c> if the CRC matches.</returns>
    public static bool IsValidSection(ReadOnlySpan<byte> section)
        => section.Length >= 4 && Compute(section) == 0;

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i << 24;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 0x80000000) != 0 ? (c << 1) ^ 0x04C11DB7 : c << 1;
            }

            table[i] = c;
        }

        return table;
    }
}
