using System.Globalization;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.Init7Tv7.Epg;

/// <summary>
/// Season and episode from an xmltv_ns episode number ("season.episode/total.part", zero based).
/// </summary>
/// <param name="Season">Season (1 based) or null.</param>
/// <param name="Episode">Episode (1 based) or null.</param>
public sealed partial record EpisodeNumber(int? Season, int? Episode)
{
    /// <summary>
    /// Parses an xmltv_ns value. A "season" of 1900 or more is a year and is ignored.
    /// </summary>
    /// <param name="value">The value, e.g. "6.0." or "3.4/5.".</param>
    /// <returns>The episode number, or null if neither part is set.</returns>
    public static EpisodeNumber? Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var m = XmlTvNs().Match(value);
        if (!m.Success)
        {
            return null;
        }

        int? season = null;
        int? episode = null;
        if (m.Groups[1].Success && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int s) && s < 1900)
        {
            season = s + 1;
        }

        if (m.Groups[2].Success && int.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int e))
        {
            episode = e + 1;
        }

        return season is null && episode is null ? null : new EpisodeNumber(season, episode);
    }

    [GeneratedRegex(@"^\s*(\d+)?(?:\s*/\s*\d+)?\s*\.\s*(\d+)?(?:\s*/\s*\d+)?\s*\.")]
    private static partial Regex XmlTvNs();
}
