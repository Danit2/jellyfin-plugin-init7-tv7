using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using Jellyfin.Plugin.Init7Tv7.Catalog;

namespace Jellyfin.Plugin.Init7Tv7.Epg;

/// <summary>
/// Programme pictures from an XMLTV file, found again by channel, start time and title.
/// Init7's own guide has no pictures, so they can come from another guide of the same channels.
/// </summary>
public sealed class PictureIndex
{
    /// <summary>Two programmes starting this close to each other are taken as the same broadcast.</summary>
    internal static readonly TimeSpan SameSlot = TimeSpan.FromMinutes(2);

    /// <summary>With a matching title, the start may differ this much.</summary>
    internal static readonly TimeSpan SameTitleSlot = TimeSpan.FromMinutes(10);

    private readonly Dictionary<string, Entry[]> _byKey;

    private PictureIndex(Dictionary<string, Entry[]> byKey, int channels)
    {
        _byKey = byKey;
        Channels = channels;
        Count = byKey.Values.Sum(e => e.Length);
    }

    /// <summary>Gets an empty index.</summary>
    public static PictureIndex Empty { get; } = new(new Dictionary<string, Entry[]>(StringComparer.Ordinal), 0);

    /// <summary>Gets the number of programmes with a picture.</summary>
    public int Count { get; }

    /// <summary>Gets the number of Init7 channels the file has pictures for.</summary>
    public int Channels { get; }

    /// <summary>
    /// Reads an XMLTV file (plain or gzip) and keeps the pictures of programmes on known channels.
    /// </summary>
    /// <param name="xml">The XMLTV document.</param>
    /// <param name="channels">The Init7 channels.</param>
    /// <param name="fromUtc">Programmes ending before this are skipped.</param>
    /// <param name="toUtc">Programmes starting after this are skipped.</param>
    /// <returns>The index.</returns>
    public static PictureIndex Parse(Stream xml, IReadOnlyList<Init7Channel> channels, DateTime fromUtc, DateTime toUtc)
    {
        var matcher = new ChannelMatcher(channels);
        var keysById = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        var entries = new Dictionary<string, List<Entry>>(StringComparer.Ordinal);
        var urls = new Dictionary<string, string>(StringComparer.Ordinal);

        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreWhitespace = true,
            CloseInput = false,
        };

        using var reader = XmlReader.Create(xml, settings);
        reader.MoveToContent();
        while (!reader.EOF)
        {
            if (reader.NodeType == XmlNodeType.Element && reader.Name == "channel")
            {
                var id = reader.GetAttribute("id");
                var (names, icon) = ReadChannel(reader);
                if (!string.IsNullOrEmpty(id))
                {
                    var keys = matcher.Match(id, names, icon);
                    if (keys.Length > 0)
                    {
                        keysById[id] = keys;
                    }
                }

                reader.Read();
                continue;
            }

            if (reader.NodeType == XmlNodeType.Element && reader.Name == "programme")
            {
                var channelId = reader.GetAttribute("channel");
                var start = ParseTime(reader.GetAttribute("start"));
                var stop = ParseTime(reader.GetAttribute("stop"));
                if (channelId is null || start is null || !keysById.TryGetValue(channelId, out var keys)
                    || start.Value > toUtc || (stop ?? start.Value) < fromUtc)
                {
                    // Skip moves on to the next node by itself.
                    reader.Skip();
                    continue;
                }

                var (title, picture) = ReadProgramme(reader);
                reader.Read();
                if (picture is null)
                {
                    continue;
                }

                // Many programmes share a picture; keep one string per URL.
                if (!urls.TryGetValue(picture, out var url))
                {
                    url = picture;
                    urls[picture] = url;
                }

                var entry = new Entry(start.Value, NormalizeTitle(title), url);
                foreach (var key in keys)
                {
                    if (!entries.TryGetValue(key, out var list))
                    {
                        list = new List<Entry>();
                        entries[key] = list;
                    }

                    list.Add(entry);
                }

                continue;
            }

            reader.Read();
        }

        var byKey = entries.ToDictionary(e => e.Key, e => e.Value.OrderBy(x => x.StartUtc).ToArray(), StringComparer.Ordinal);
        return new PictureIndex(byKey, byKey.Count);
    }

    /// <summary>
    /// Finds the picture of a programme.
    /// </summary>
    /// <param name="key">The channel key.</param>
    /// <param name="startUtc">The start of the programme.</param>
    /// <param name="title">The title of the programme.</param>
    /// <returns>The picture URL, or null.</returns>
    public string? Find(string key, DateTime startUtc, string? title)
    {
        if (!_byKey.TryGetValue(key, out var list) || list.Length == 0)
        {
            return null;
        }

        var wanted = NormalizeTitle(title);
        int index = LowerBound(list, startUtc - SameTitleSlot);
        Entry? bySlot = null;
        TimeSpan bestSlot = TimeSpan.MaxValue;
        Entry? byTitle = null;
        TimeSpan bestTitle = TimeSpan.MaxValue;

        for (int i = index; i < list.Length && list[i].StartUtc <= startUtc + SameTitleSlot; i++)
        {
            var e = list[i];
            var diff = (e.StartUtc - startUtc).Duration();
            if (wanted.Length > 0 && TitlesMatch(wanted, e.Title) && diff < bestTitle)
            {
                byTitle = e;
                bestTitle = diff;
            }

            if (diff <= SameSlot && diff < bestSlot)
            {
                bySlot = e;
                bestSlot = diff;
            }
        }

        return (byTitle ?? bySlot)?.Url;
    }

    /// <summary>
    /// Reads an XMLTV time such as "20261218195800 +0100".
    /// </summary>
    /// <param name="value">The text.</param>
    /// <returns>The time in UTC, or null.</returns>
    internal static DateTime? ParseTime(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim();
        int space = text.IndexOf(' ', StringComparison.Ordinal);
        var stamp = space > 0 ? text[..space] : text;
        var zone = space > 0 ? text[(space + 1)..].Trim() : string.Empty;
        if (stamp.Length > 14)
        {
            stamp = stamp[..14];
        }

        if (!DateTime.TryParseExact(stamp, "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)
            && !DateTime.TryParseExact(stamp, "yyyyMMddHHmm", CultureInfo.InvariantCulture, DateTimeStyles.None, out local))
        {
            return null;
        }

        var offset = TimeSpan.Zero;
        if (zone.Length == 5 && (zone[0] == '+' || zone[0] == '-')
            && int.TryParse(zone.AsSpan(1, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int hours)
            && int.TryParse(zone.AsSpan(3, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int minutes))
        {
            offset = new TimeSpan(hours, minutes, 0);
            if (zone[0] == '-')
            {
                offset = -offset;
            }
        }

        return DateTime.SpecifyKind(local - offset, DateTimeKind.Utc);
    }

    /// <summary>
    /// Reduces a title to lower-case letters and digits.
    /// </summary>
    /// <param name="title">The title.</param>
    /// <returns>The normalized title.</returns>
    internal static string NormalizeTitle(string? title)
    {
        if (string.IsNullOrEmpty(title))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(title.Length);
        foreach (var ch in title.Normalize(NormalizationForm.FormD))
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
        }

        return sb.ToString();
    }

    private static bool TitlesMatch(string a, string b)
        => a.Length > 0 && b.Length > 0
            && (a == b || (Math.Min(a.Length, b.Length) >= 5 && (a.StartsWith(b, StringComparison.Ordinal) || b.StartsWith(a, StringComparison.Ordinal))));

    private static int LowerBound(Entry[] list, DateTime value)
    {
        int lo = 0;
        int hi = list.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (list[mid].StartUtc < value)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }

    private static (List<string> Names, string? Icon) ReadChannel(XmlReader reader)
    {
        var names = new List<string>();
        string? icon = null;
        if (reader.IsEmptyElement)
        {
            return (names, icon);
        }

        int depth = reader.Depth;
        reader.Read();
        while (!reader.EOF && reader.Depth > depth)
        {
            if (reader.NodeType == XmlNodeType.Element && reader.Depth == depth + 1 && reader.Name == "display-name")
            {
                // Moves on to the next node by itself.
                var name = reader.ReadElementContentAsString();
                if (!string.IsNullOrWhiteSpace(name))
                {
                    names.Add(name.Trim());
                }

                continue;
            }

            if (reader.NodeType == XmlNodeType.Element && reader.Depth == depth + 1 && reader.Name == "icon")
            {
                icon ??= reader.GetAttribute("src");
            }

            reader.Read();
        }

        return (names, icon);
    }

    private static (string? Title, string? Picture) ReadProgramme(XmlReader reader)
    {
        string? title = null;
        string? picture = null;
        if (reader.IsEmptyElement)
        {
            return (title, picture);
        }

        int depth = reader.Depth;
        reader.Read();
        while (!reader.EOF && reader.Depth > depth)
        {
            if (reader.NodeType == XmlNodeType.Element && reader.Depth == depth + 1)
            {
                if (reader.Name == "title" && title is null)
                {
                    // Moves on to the next node by itself.
                    title = reader.ReadElementContentAsString();
                    continue;
                }

                if (reader.Name == "icon" && picture is null)
                {
                    var src = reader.GetAttribute("src")?.Trim();
                    if (src is not null && (src.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || src.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
                    {
                        picture = src;
                    }
                }
            }

            reader.Read();
        }

        return (title, picture);
    }

    private readonly record struct Entry(DateTime StartUtc, string Title, string Url);

    /// <summary>
    /// Maps XMLTV channels to Init7 channel keys: by Init7's canonical name, by the logo file, or by name.
    /// </summary>
    private sealed class ChannelMatcher
    {
        private static readonly HashSet<string> QualityWords = new(StringComparer.Ordinal) { "hd", "fhd", "uhd", "sd", "4k" };

        private readonly Dictionary<string, HashSet<string>> _byId = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, HashSet<string>> _byLogo = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, HashSet<string>> _byName = new(StringComparer.Ordinal);

        public ChannelMatcher(IReadOnlyList<Init7Channel> channels)
        {
            foreach (var c in channels)
            {
                Add(_byId, c.CanonicalName, c.Key);
                Add(_byId, c.TvgName, c.Key);
                Add(_byLogo, LogoFile(c.Logo), c.Key);
                Add(_byName, NormalizeName(c.Name), c.Key);
            }
        }

        public string[] Match(string id, IReadOnlyList<string> names, string? icon)
        {
            if (_byId.TryGetValue(id, out var keys))
            {
                return keys.ToArray();
            }

            var logo = LogoFile(icon);
            if (logo is not null && _byLogo.TryGetValue(logo, out keys))
            {
                return keys.ToArray();
            }

            // Init7 logo files are named like "1102_SRF1.ch.png", which holds the tvg-name "SRF1.ch".
            var stem = LogoStem(logo);
            if (stem is not null && _byId.TryGetValue(stem, out keys))
            {
                return keys.ToArray();
            }

            foreach (var name in names)
            {
                if (_byName.TryGetValue(NormalizeName(name), out keys))
                {
                    return keys.ToArray();
                }
            }

            return Array.Empty<string>();
        }

        private static void Add(Dictionary<string, HashSet<string>> map, string? value, string key)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            if (!map.TryGetValue(value, out var set))
            {
                set = new HashSet<string>(StringComparer.Ordinal);
                map[value] = set;
            }

            set.Add(key);
        }

        /// <summary>The file name of a logo URL, for example "1102_SRF1.ch.png".</summary>
        private static string? LogoFile(string? url)
        {
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
            {
                return null;
            }

            var file = uri.Segments.Length > 0 ? Uri.UnescapeDataString(uri.Segments[^1]) : string.Empty;
            return file.Length > 4 ? file : null;
        }

        private static string? LogoStem(string? file)
        {
            if (file is null)
            {
                return null;
            }

            int dot = file.LastIndexOf('.');
            var stem = dot > 0 ? file[..dot] : file;
            int underscore = stem.IndexOf('_', StringComparison.Ordinal);
            if (underscore > 0 && stem[..underscore].All(char.IsDigit))
            {
                stem = stem[(underscore + 1)..];
            }

            return stem.Length > 1 ? stem : null;
        }

        /// <summary>"SRF 1 HD" and "SRF 1" become "srf1"; only a separate word "HD" is dropped, so "ShF" stays "shf".</summary>
        private static string NormalizeName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return string.Empty;
            }

            var words = name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToList();
            while (words.Count > 1 && QualityWords.Contains(NormalizeTitle(words[^1])))
            {
                words.RemoveAt(words.Count - 1);
            }

            return NormalizeTitle(string.Concat(words));
        }
    }
}
