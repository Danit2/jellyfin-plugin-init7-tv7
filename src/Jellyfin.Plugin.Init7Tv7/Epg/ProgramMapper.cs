using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using MediaBrowser.Controller.LiveTv;

namespace Jellyfin.Plugin.Init7Tv7.Epg;

/// <summary>
/// Turns guide programmes into Jellyfin <see cref="ProgramInfo"/>.
/// </summary>
public static class ProgramMapper
{
    private static readonly string[] MovieWords = { "movie", "film", "spielfilm", "feature" };
    private static readonly string[] SeriesWords = { "series", "serie", "soap", "sitcom", "telenovela" };
    private static readonly string[] NewsWords = { "news", "nachrichten", "current affairs", "weather" };
    private static readonly string[] SportsWords = { "sport" };
    private static readonly string[] KidsWords = { "kids", "children", "kinder", "cartoon" };
    private static readonly string[] EducationWords = { "documentary", "education", "science", "nature", "dokumentation" };

    /// <summary>
    /// Maps a programme.
    /// </summary>
    /// <param name="program">The programme.</param>
    /// <param name="channelId">The Jellyfin channel ID.</param>
    /// <param name="allProgramsAsSeries">Whether every non-movie programme gets a series ID.</param>
    /// <param name="extendedDescription">Whether credits and country are added to the description.</param>
    /// <param name="images">Whether the programme picture is passed on.</param>
    /// <param name="fallbackImageUrl">A picture from another source, used if Init7 has none.</param>
    /// <returns>The program info.</returns>
    public static ProgramInfo ToProgramInfo(EpgProgram program, string channelId, bool allProgramsAsSeries, bool extendedDescription, bool images = true, string? fallbackImageUrl = null)
    {
        var categories = program.Categories;
        bool movie = HasAny(categories, MovieWords) && !HasAny(categories, SeriesWords);
        bool series = !movie && (program.Episode is not null || HasAny(categories, SeriesWords) || allProgramsAsSeries);
        var title = string.IsNullOrWhiteSpace(program.Title) ? "?" : program.Title;

        var info = new ProgramInfo
        {
            Id = "init7_" + program.Pk,
            ChannelId = channelId,
            Name = title,
            EpisodeTitle = program.SubTitle,
            Overview = BuildOverview(program, extendedDescription),
            StartDate = program.StartUtc,
            EndDate = program.EndUtc,
            Genres = categories.ToList(),
            IsMovie = movie,
            IsSeries = series,
            IsNews = HasAny(categories, NewsWords),
            IsSports = HasAny(categories, SportsWords),
            IsKids = HasAny(categories, KidsWords),
            IsEducational = HasAny(categories, EducationWords),
            SeasonNumber = program.Episode?.Season,
            EpisodeNumber = program.Episode?.Episode,
            OfficialRating = program.Rating,
            ImageUrl = images ? program.ImageUrl ?? fallbackImageUrl : null,
            ProductionYear = program.Year,
        };

        if (series)
        {
            info.SeriesId = Hash(NormalizeTitle(title));
            string episodeKey;
            if (program.Episode is { } ep && (ep.Season is not null || ep.Episode is not null))
            {
                episodeKey = string.Create(CultureInfo.InvariantCulture, $"S{ep.Season ?? 0}E{ep.Episode ?? 0}");
            }
            else if (!string.IsNullOrWhiteSpace(program.SubTitle))
            {
                episodeKey = NormalizeTitle(program.SubTitle);
            }
            else
            {
                episodeKey = program.StartUtc.Ticks.ToString(CultureInfo.InvariantCulture);
            }

            info.ShowId = Hash(NormalizeTitle(title) + "|" + episodeKey);
        }
        else
        {
            info.ShowId = Hash(NormalizeTitle(title) + "|" + program.StartUtc.Ticks.ToString(CultureInfo.InvariantCulture));
        }

        return info;
    }

    /// <summary>
    /// Builds the description text.
    /// </summary>
    /// <param name="program">The programme.</param>
    /// <param name="extended">Whether to add credits and country.</param>
    /// <returns>The description or null.</returns>
    public static string? BuildOverview(EpgProgram program, bool extended)
    {
        if (!extended)
        {
            return program.Description;
        }

        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(program.Description))
        {
            lines.Add(program.Description);
        }

        var facts = new List<string>();
        AddCredits(facts, program, "Regie", "director");
        AddCredits(facts, program, "Moderation", "host", "presenter");
        AddCredits(facts, program, "Mit", "actor", "guest");
        if (!string.IsNullOrWhiteSpace(program.Country))
        {
            facts.Add(program.Year is { } year
                ? string.Create(CultureInfo.InvariantCulture, $"{program.Country} {year}")
                : program.Country);
        }

        if (facts.Count > 0)
        {
            lines.Add(string.Join(" · ", facts));
        }

        return lines.Count == 0 ? null : string.Join("\n\n", lines);
    }

    private static void AddCredits(List<string> facts, EpgProgram program, string label, params string[] roles)
    {
        var names = program.Credits
            .Where(c => roles.Contains(c.Role, StringComparer.OrdinalIgnoreCase))
            .Select(c => c.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(6)
            .ToList();
        if (names.Count > 0)
        {
            facts.Add(label + ": " + string.Join(", ", names));
        }
    }

    private static bool HasAny(IReadOnlyList<string> categories, string[] words)
    {
        foreach (var c in categories)
        {
            foreach (var w in words)
            {
                if (c.Contains(w, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string NormalizeTitle(string title)
        => string.Join(' ', title.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static string Hash(string text)
        => Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
}
