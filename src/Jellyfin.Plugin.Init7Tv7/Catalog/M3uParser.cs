using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.Init7Tv7.Catalog;

/// <summary>
/// One entry of an M3U playlist.
/// </summary>
/// <param name="Url">The stream URL.</param>
/// <param name="Name">The display name after the comma.</param>
/// <param name="Attributes">The #EXTINF attributes (tvg-name, tvg-logo, group-title, ...).</param>
public sealed record M3uEntry(string Url, string Name, IReadOnlyDictionary<string, string> Attributes)
{
    /// <summary>
    /// Gets an attribute or an empty string.
    /// </summary>
    /// <param name="key">The attribute name.</param>
    /// <returns>The value.</returns>
    public string Attr(string key) => Attributes.TryGetValue(key, out var v) ? v : string.Empty;
}

/// <summary>
/// Parses extended M3U playlists.
/// </summary>
public static partial class M3uParser
{
    /// <summary>
    /// Parses a playlist.
    /// </summary>
    /// <param name="text">The playlist text.</param>
    /// <returns>The entries in playlist order.</returns>
    public static List<M3uEntry> Parse(string? text)
    {
        var result = new List<M3uEntry>();
        if (string.IsNullOrEmpty(text))
        {
            return result;
        }

        string? info = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (line.StartsWith("#EXTINF", StringComparison.OrdinalIgnoreCase))
            {
                info = line;
                continue;
            }

            if (line.StartsWith('#'))
            {
                continue;
            }

            if (info is null || !UrlRegex().IsMatch(line))
            {
                continue;
            }

            var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in AttributeRegex().Matches(info))
            {
                attributes[m.Groups[1].Value] = m.Groups[2].Value;
            }

            int lastQuote = info.LastIndexOf('"');
            int comma = info.IndexOf(',', Math.Max(0, lastQuote));
            if (comma < 0)
            {
                comma = info.IndexOf(',', StringComparison.Ordinal);
            }

            var name = comma >= 0 ? info[(comma + 1)..].Trim() : string.Empty;
            result.Add(new M3uEntry(line, name, attributes));
            info = null;
        }

        return result;
    }

    /// <summary>
    /// Turns a stream URL like <c>udp://@233.50.230.80:5000</c> into the address <c>233.50.230.80:5000</c>.
    /// </summary>
    /// <param name="url">The URL.</param>
    /// <returns>The address, or null if it is not a UDP/RTP URL.</returns>
    public static string? AddressFromUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        var m = AddressRegex().Match(url.Trim());
        return m.Success ? m.Groups[1].Value + ":" + m.Groups[2].Value : null;
    }

    [GeneratedRegex(@"^(udp|rtp|https?)://", RegexOptions.IgnoreCase)]
    private static partial Regex UrlRegex();

    [GeneratedRegex(@"([\w-]+)=""([^""]*)""")]
    private static partial Regex AttributeRegex();

    [GeneratedRegex(@"^(?:udp|rtp)://@?(\d{1,3}\.\d{1,3}\.\d{1,3}\.\d{1,3}):(\d{1,5})", RegexOptions.IgnoreCase)]
    private static partial Regex AddressRegex();
}
