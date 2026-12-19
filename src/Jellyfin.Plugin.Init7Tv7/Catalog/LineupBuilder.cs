using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Jellyfin.Plugin.Init7Tv7.Api;

namespace Jellyfin.Plugin.Init7Tv7.Catalog;

/// <summary>
/// How the Full HD versions of the SRG channels are used.
/// </summary>
public enum FhdMode
{
    /// <summary>The Full HD stream replaces the 720p stream of the same channel.</summary>
    Replace,

    /// <summary>The Full HD version is an additional channel.</summary>
    Separate,

    /// <summary>Full HD is not used.</summary>
    Off,
}

/// <summary>
/// Options for building the lineup.
/// </summary>
public sealed class LineupOptions
{
    /// <summary>Gets or sets the Full HD mode.</summary>
    public FhdMode Fhd { get; set; } = FhdMode.Replace;

    /// <summary>Gets or sets the language order (empty: Init7's order).</summary>
    public IReadOnlyList<string> LanguageOrder { get; set; } = Array.Empty<string>();

    /// <summary>Gets or sets the hidden groups.</summary>
    public IReadOnlyCollection<string> HiddenGroups { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Creates options from the plugin settings.
    /// </summary>
    /// <param name="fhdMode">The FHD mode text.</param>
    /// <param name="languageOrder">Comma separated languages.</param>
    /// <param name="hiddenGroups">Comma separated groups.</param>
    /// <returns>The options.</returns>
    public static LineupOptions From(string? fhdMode, string? languageOrder, string? hiddenGroups)
    {
        static string[] Split(string? s) => (s ?? string.Empty)
            .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => x.ToLowerInvariant())
            .ToArray();

        return new LineupOptions
        {
            Fhd = Enum.TryParse<FhdMode>(fhdMode, true, out var mode) ? mode : FhdMode.Replace,
            LanguageOrder = Split(languageOrder),
            HiddenGroups = new HashSet<string>(Split(hiddenGroups), StringComparer.OrdinalIgnoreCase),
        };
    }
}

/// <summary>
/// Builds the channel lineup from Init7's multicast M3U, the channel API and the Full HD list.
/// The multicast address is the key shared by all three and by the programme guide.
/// </summary>
public static class LineupBuilder
{
    /// <summary>
    /// Builds the lineup.
    /// </summary>
    /// <param name="m3u">The multicast M3U text (may be empty).</param>
    /// <param name="apiChannels">Channels from the API (may be empty).</param>
    /// <param name="fhdM3u">The Full HD multicast M3U text (may be empty).</param>
    /// <param name="options">The options.</param>
    /// <returns>The channels with numbers.</returns>
    public static List<Init7Channel> Build(string? m3u, IReadOnlyList<ApiChannel> apiChannels, string? fhdM3u, LineupOptions options)
    {
        var list = new List<Init7Channel>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var apiByKey = new Dictionary<string, ApiChannel>(StringComparer.Ordinal);
        foreach (var c in apiChannels)
        {
            var key = M3uParser.AddressFromUrl(c.Src);
            if (key is not null)
            {
                apiByKey.TryAdd(key, c);
            }
        }

        foreach (var e in M3uParser.Parse(m3u))
        {
            var key = M3uParser.AddressFromUrl(e.Url);
            if (key is null || !seen.Add(key))
            {
                continue;
            }

            apiByKey.TryGetValue(key, out var api);
            var name = string.IsNullOrWhiteSpace(e.Name) ? api?.Name ?? key : e.Name;
            var group = e.Attr("group-title");
            if (string.IsNullOrWhiteSpace(group))
            {
                group = api?.Language ?? string.Empty;
            }

            list.Add(new Init7Channel
            {
                Id = Init7Channel.BuildId(key),
                Key = key,
                StreamAddress = key,
                Name = name,
                Logo = FirstNonEmpty(e.Attr("tvg-logo"), api?.Logo),
                Group = group.ToLowerInvariant(),
                TvgName = e.Attr("tvg-name"),
                CanonicalName = api?.CanonicalName ?? string.Empty,
                IsHd = api?.Hd ?? name.Contains("HD", StringComparison.Ordinal),
                IsRadio = group.Contains("radio", StringComparison.OrdinalIgnoreCase),
            });
        }

        // Channels of the API that are missing in the M3U (or no M3U at all).
        foreach (var c in apiChannels
            .Where(c => c.Visible != false)
            .OrderBy(c => c.LangOrderNum ?? int.MaxValue)
            .ThenBy(c => c.OrderNum ?? int.MaxValue))
        {
            var key = M3uParser.AddressFromUrl(c.Src);
            if (key is null || !seen.Add(key))
            {
                continue;
            }

            list.Add(new Init7Channel
            {
                Id = Init7Channel.BuildId(key),
                Key = key,
                StreamAddress = key,
                Name = c.Name ?? key,
                Logo = c.Logo,
                Group = (c.Language ?? string.Empty).ToLowerInvariant(),
                TvgName = c.CanonicalName ?? string.Empty,
                CanonicalName = c.CanonicalName ?? string.Empty,
                IsHd = c.Hd ?? false,
            });
        }

        ApplyFhd(list, fhdM3u, options.Fhd);

        list = list.Where(c => !IsHidden(c.Group, options.HiddenGroups)).ToList();

        if (options.LanguageOrder.Count > 0)
        {
            var rank = options.LanguageOrder
                .Select((lang, index) => (lang, index))
                .GroupBy(t => t.lang, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().index, StringComparer.OrdinalIgnoreCase);
            list = list
                .Select((c, index) => (c, index))
                .OrderBy(t => rank.TryGetValue(t.c.Group, out int r) ? r : int.MaxValue)
                .ThenBy(t => t.index)
                .Select(t => t.c)
                .ToList();
        }

        for (int i = 0; i < list.Count; i++)
        {
            list[i].Number = (i + 1).ToString(CultureInfo.InvariantCulture);
        }

        return list;
    }

    private static void ApplyFhd(List<Init7Channel> list, string? fhdM3u, FhdMode mode)
    {
        if (mode == FhdMode.Off || string.IsNullOrWhiteSpace(fhdM3u))
        {
            return;
        }

        var fhdByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in M3uParser.Parse(fhdM3u))
        {
            var address = M3uParser.AddressFromUrl(e.Url);
            var tvgName = e.Attr("tvg-name");
            if (address is not null && tvgName.Length > 0)
            {
                fhdByName.TryAdd(tvgName, address);
            }
        }

        if (fhdByName.Count == 0)
        {
            return;
        }

        for (int i = 0; i < list.Count; i++)
        {
            var c = list[i];
            if (c.TvgName.Length == 0 || !fhdByName.TryGetValue(c.TvgName, out var address) || address == c.Key)
            {
                continue;
            }

            if (mode == FhdMode.Replace)
            {
                c.StreamAddress = address;
                c.IsFhd = true;
                c.IsHd = true;
            }
            else
            {
                list.Insert(i + 1, new Init7Channel
                {
                    Id = Init7Channel.BuildId(c.Key, "_fhd"),
                    Key = c.Key,
                    StreamAddress = address,
                    Name = c.Name + " FHD",
                    Logo = c.Logo,
                    Group = c.Group,
                    TvgName = c.TvgName,
                    CanonicalName = c.CanonicalName,
                    IsFhd = true,
                    IsHd = true,
                });
                i++;
            }
        }
    }

    private static bool IsHidden(string group, IReadOnlyCollection<string> hidden)
    {
        if (hidden.Count == 0)
        {
            return false;
        }

        if (hidden.Contains(group))
        {
            return true;
        }

        // "world" stands for every group that is not one of the four main languages.
        return hidden.Contains("world") && group is not ("de" or "fr" or "it" or "en");
    }

    private static string? FirstNonEmpty(params string?[] values)
        => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
}
