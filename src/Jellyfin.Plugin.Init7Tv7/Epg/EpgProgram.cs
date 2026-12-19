using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Jellyfin.Plugin.Init7Tv7.Api;
using Jellyfin.Plugin.Init7Tv7.Catalog;

namespace Jellyfin.Plugin.Init7Tv7.Epg;

/// <summary>
/// One programme of the guide.
/// </summary>
public sealed class EpgProgram
{
    /// <summary>Gets or sets the Init7 primary key (a UUID).</summary>
    public string Pk { get; set; } = string.Empty;

    /// <summary>Gets or sets the channel key (multicast address).</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>Gets or sets the start (UTC).</summary>
    public DateTime StartUtc { get; set; }

    /// <summary>Gets or sets the end (UTC).</summary>
    public DateTime EndUtc { get; set; }

    /// <summary>Gets or sets the title.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Gets or sets the episode title.</summary>
    public string? SubTitle { get; set; }

    /// <summary>Gets or sets the description.</summary>
    public string? Description { get; set; }

    /// <summary>Gets or sets the categories.</summary>
    public IReadOnlyList<string> Categories { get; set; } = Array.Empty<string>();

    /// <summary>Gets or sets the production country.</summary>
    public string? Country { get; set; }

    /// <summary>Gets or sets the URL of a picture of the programme.</summary>
    public string? ImageUrl { get; set; }

    /// <summary>Gets or sets season and episode.</summary>
    public EpisodeNumber? Episode { get; set; }

    /// <summary>Gets or sets the age rating.</summary>
    public string? Rating { get; set; }

    /// <summary>Gets or sets the production year.</summary>
    public int? Year { get; set; }

    /// <summary>Gets or sets the credits (role, name).</summary>
    public IReadOnlyList<(string Role, string Name)> Credits { get; set; } = Array.Empty<(string, string)>();

    /// <summary>
    /// Converts an API item.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <returns>The programme, or null if it lacks a channel or times.</returns>
    public static EpgProgram? FromApi(ApiEpgItem item)
    {
        var key = M3uParser.AddressFromUrl(item.GetChannelSrc());
        if (key is null || item.Timeslot is null
            || !TryParseTime(item.Timeslot.Lower, out var start)
            || !TryParseTime(item.Timeslot.Upper, out var end)
            || end <= start)
        {
            return null;
        }

        string? rating = null;
        if (string.Equals(item.RatingSystem, "age", StringComparison.OrdinalIgnoreCase) && item.Rating is { } r)
        {
            rating = LenientJson.AsText(r);
        }

        int? year = null;
        if (item.Date is { } d)
        {
            var text = LenientJson.AsText(d);
            if (text is { Length: >= 4 } && int.TryParse(text.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out int y) && y is > 1900 and < 2200)
            {
                year = y;
            }
        }

        // Without a primary key the channel and start time identify the programme.
        var pk = string.IsNullOrWhiteSpace(item.Pk)
            ? key + "@" + start.Ticks.ToString(CultureInfo.InvariantCulture)
            : item.Pk.Trim();

        return new EpgProgram
        {
            Pk = pk,
            Key = key,
            StartUtc = start,
            EndUtc = end,
            Title = (item.Title ?? string.Empty).Trim(),
            SubTitle = string.IsNullOrWhiteSpace(item.SubTitle) ? null : item.SubTitle.Trim(),
            Description = string.IsNullOrWhiteSpace(item.Desc) ? null : item.Desc.Trim(),
            Categories = item.Categories?.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).ToList() ?? new List<string>(),
            Country = string.IsNullOrWhiteSpace(item.Country) ? null : item.Country.Trim(),
            ImageUrl = item.Icons?.Select(i => i?.Trim()).FirstOrDefault(i => i is not null && (i.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || i.StartsWith("http://", StringComparison.OrdinalIgnoreCase))),
            Episode = EpisodeNumber.Parse(item.EpisodeNum),
            Rating = string.IsNullOrWhiteSpace(rating) ? null : rating,
            Year = year,
            Credits = item.Credits?
                .Where(c => !string.IsNullOrWhiteSpace(c.Name))
                .Select(c => ((c.Position ?? string.Empty).ToLowerInvariant(), c.Name!.Trim()))
                .ToList() ?? new List<(string, string)>(),
        };
    }

    private static bool TryParseTime(string? text, out DateTime utc)
    {
        if (!string.IsNullOrWhiteSpace(text)
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
        {
            utc = dto.UtcDateTime;
            return true;
        }

        utc = default;
        return false;
    }
}
