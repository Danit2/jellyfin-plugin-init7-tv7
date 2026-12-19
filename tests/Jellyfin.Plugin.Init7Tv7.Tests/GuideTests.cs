using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Jellyfin.Plugin.Init7Tv7.Api;
using Jellyfin.Plugin.Init7Tv7.Epg;
using Jellyfin.Plugin.Init7Tv7.Streaming;
using Jellyfin.Plugin.Init7Tv7.Streaming.Ts;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Jellyfin.Plugin.Init7Tv7.Tests;

public class GuideTests
{
    private const string Json = """
        {
          "pk": 4711,
          "timeslot": { "lower": "2026-12-18T19:30:00+01:00", "upper": "2026-12-18T20:00:00+01:00" },
          "title": "Tagesschau",
          "sub_title": null,
          "desc": "Nachrichten",
          "categories": ["News"],
          "country": "Deutschland",
          "episode_num": null,
          "rating": "0",
          "rating_system": "age",
          "credits": [{ "position": "host", "name": "Jens Riewa" }],
          "channel": { "pk": 5, "src": "udp://@233.50.230.80:5000", "name": "Das Erste HD" }
        }
        """;

    [Fact]
    public void ReadsApiProgramme()
    {
        var item = JsonSerializer.Deserialize<ApiEpgItem>(Json)!;
        var program = EpgProgram.FromApi(item)!;

        Assert.Equal("233.50.230.80:5000", program.Key);
        Assert.Equal(new DateTime(2026, 12, 18, 18, 30, 0, DateTimeKind.Utc), program.StartUtc);
        Assert.Equal(DateTimeKind.Utc, program.StartUtc.Kind);
        Assert.Equal("0", program.Rating);
        Assert.Single(program.Credits);
    }

    [Fact]
    public void SkipsProgrammeWithoutChannelObject()
    {
        var item = JsonSerializer.Deserialize<ApiEpgItem>(Json.Replace("\"channel\": { \"pk\": 5, \"src\": \"udp://@233.50.230.80:5000\", \"name\": \"Das Erste HD\" }", "\"channel\": 5", StringComparison.Ordinal))!;
        Assert.Null(EpgProgram.FromApi(item));
    }

    [Fact]
    public void NewsGetsSeriesIdSoItCanBeRecordedAsSeries()
    {
        var program = EpgProgram.FromApi(JsonSerializer.Deserialize<ApiEpgItem>(Json)!)!;
        var info = ProgramMapper.ToProgramInfo(program, "init7_x", allProgramsAsSeries: true, extendedDescription: true);

        Assert.True(info.IsNews);
        Assert.True(info.IsSeries);
        Assert.False(info.IsMovie);
        Assert.False(string.IsNullOrEmpty(info.SeriesId));
        Assert.Contains("Moderation: Jens Riewa", info.Overview!, StringComparison.Ordinal);
        Assert.Contains("Deutschland", info.Overview!, StringComparison.Ordinal);

        var tomorrow = new EpgProgram { Pk = 2, Title = "Tagesschau ", StartUtc = program.StartUtc.AddDays(1), EndUtc = program.EndUtc.AddDays(1), Categories = new[] { "News" } };
        var next = ProgramMapper.ToProgramInfo(tomorrow, "init7_x", true, true);
        Assert.Equal(info.SeriesId, next.SeriesId);
        Assert.NotEqual(info.ShowId, next.ShowId);
    }

    [Fact]
    public void MovieIsNotSeries()
    {
        var movie = new EpgProgram
        {
            Pk = 3,
            Title = "Ein Film",
            StartUtc = DateTime.UtcNow,
            EndUtc = DateTime.UtcNow.AddHours(2),
            Categories = new[] { "Movie", "Comedy" },
        };
        var info = ProgramMapper.ToProgramInfo(movie, "c", true, false);

        Assert.True(info.IsMovie);
        Assert.False(info.IsSeries);
        Assert.Null(info.SeriesId);
    }

    [Fact]
    public void EpisodesGetSeasonAndEpisode()
    {
        var ep = new EpgProgram
        {
            Pk = 4,
            Title = "Tatort",
            SubTitle = "Der Fall",
            StartUtc = DateTime.UtcNow,
            EndUtc = DateTime.UtcNow.AddMinutes(90),
            Categories = new[] { "Series", "Crime" },
            Episode = EpisodeNumber.Parse("51.11."),
        };
        var info = ProgramMapper.ToProgramInfo(ep, "c", false, false);

        Assert.True(info.IsSeries);
        Assert.Equal(52, info.SeasonNumber);
        Assert.Equal(12, info.EpisodeNumber);
        Assert.Equal("Der Fall", info.EpisodeTitle);
    }

    [Fact]
    public void LabelsAccessibilityTracks()
    {
        var sink = new CollectingSink();
        var processor = new TsStreamProcessor(sink, new TsProcessorOptions(), () => 0);
        foreach (var d in TsTestStream.Typical(10).Datagrams())
        {
            processor.Process(d);
        }

        var streams = new List<MediaStream>
        {
            new() { Type = MediaStreamType.Video, Index = 0, Codec = "h264" },
            new() { Type = MediaStreamType.Audio, Index = 1, Codec = "mp2" },
            new() { Type = MediaStreamType.Audio, Index = 2, Codec = "ac3" },
            new() { Type = MediaStreamType.Audio, Index = 3, Codec = "mp2", Language = "nar" },
            new() { Type = MediaStreamType.Audio, Index = 4, Codec = "mp2" },
            new() { Type = MediaStreamType.Subtitle, Index = 5, Codec = "dvb_teletext" },
        };

        MediaInfoService.Label(streams, processor.Layout!);

        Assert.True(streams[1].IsDefault);
        Assert.False(streams[2].IsDefault);
        Assert.Equal("deu", streams[1].Language);
        Assert.Equal("Klare Sprache", streams[3].Title);
        Assert.True(streams[3].IsHearingImpaired);
        Assert.Equal("deu", streams[3].Language);
        Assert.Equal("Audiodeskription", streams[4].Title);
        Assert.Equal("Videotext", streams[5].Title);
    }
}
