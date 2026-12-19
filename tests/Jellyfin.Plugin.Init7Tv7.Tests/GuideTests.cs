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
    private static readonly JsonSerializerOptions Options = LenientJson.CreateOptions();

    private const string Json = """
        {
          "pk": "5c1f9a3e-2b7d-4e0a-9f64-1d2c3b4a5e6f",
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
          "channel": { "pk": "17efa6a3-b474-4f4e-90ae-37c8e3d984da", "src": "udp://@233.50.230.80:5000", "name": "Das Erste HD" }
        }
        """;

    [Fact]
    public void ReadsApiProgramme()
    {
        var item = JsonSerializer.Deserialize<ApiEpgItem>(Json, Options)!;
        var program = EpgProgram.FromApi(item)!;

        Assert.Equal("233.50.230.80:5000", program.Key);
        Assert.Equal(new DateTime(2026, 12, 18, 18, 30, 0, DateTimeKind.Utc), program.StartUtc);
        Assert.Equal(DateTimeKind.Utc, program.StartUtc.Kind);
        Assert.Equal("0", program.Rating);
        Assert.Single(program.Credits);
    }

    [Fact]
    public void ReadsUuidKeyAndUsesItAsProgrammeId()
    {
        var program = EpgProgram.FromApi(JsonSerializer.Deserialize<ApiEpgItem>(Json, Options)!)!;
        var info = ProgramMapper.ToProgramInfo(program, "init7_x", allProgramsAsSeries: true, extendedDescription: true);

        Assert.Equal("5c1f9a3e-2b7d-4e0a-9f64-1d2c3b4a5e6f", program.Pk);
        Assert.Equal("init7_5c1f9a3e-2b7d-4e0a-9f64-1d2c3b4a5e6f", info.Id);
    }

    [Fact]
    public void ToleratesNumbersAndOddFieldTypes()
    {
        const string odd = """
            {
              "pk": 4711,
              "timeslot": { "lower": "2026-12-18T19:30:00Z", "upper": "2026-12-18T20:00:00Z", "bounds": "[)" },
              "title": 1984,
              "sub_title": { "de": "x" },
              "desc": null,
              "categories": "Movie",
              "country": ["CH"],
              "episode_num": 12,
              "rating": 16,
              "rating_system": "age",
              "date": 2019,
              "icons": ["https://x/y.jpg"],
              "subtitles": true,
              "credits": [{ "position": "director", "name": "A" }, "B", { "name": null }],
              "channel": { "pk": "17efa6a3-b474-4f4e-90ae-37c8e3d984da", "src": "udp://@233.50.230.80:5000" }
            }
            """;
        var program = EpgProgram.FromApi(JsonSerializer.Deserialize<ApiEpgItem>(odd, Options)!)!;

        Assert.Equal("4711", program.Pk);
        Assert.Equal("1984", program.Title);
        Assert.Null(program.SubTitle);
        Assert.Equal(new[] { "Movie" }, program.Categories);
        Assert.Null(program.Country);
        Assert.Equal("16", program.Rating);
        Assert.Equal(2019, program.Year);
        Assert.Single(program.Credits);
        Assert.Equal("https://x/y.jpg", program.ImageUrl);
    }

    [Fact]
    public void ProgrammePicturesReachTheGuide()
    {
        var withPicture = Json.Replace("\"credits\":", "\"icons\": [\"\", \"/relative.jpg\", { \"src\": \"https://img.example/a.jpg\" }, \"https://img.example/b.jpg\"],\n  \"credits\":", StringComparison.Ordinal);
        var program = EpgProgram.FromApi(JsonSerializer.Deserialize<ApiEpgItem>(withPicture, Options)!)!;

        Assert.Equal("https://img.example/a.jpg", program.ImageUrl);
        Assert.Equal("https://img.example/a.jpg", ProgramMapper.ToProgramInfo(program, "c", true, true).ImageUrl);
        Assert.Null(ProgramMapper.ToProgramInfo(program, "c", true, true, images: false).ImageUrl);

        var without = EpgProgram.FromApi(JsonSerializer.Deserialize<ApiEpgItem>(Json, Options)!)!;
        Assert.Null(without.ImageUrl);
        Assert.Null(ProgramMapper.ToProgramInfo(without, "c", true, true).ImageUrl);
    }

    [Fact]
    public void ReadsRealChannelEntry()
    {
        // An entry of tvchannel/ as Init7 returns it (primary keys are UUIDs).
        const string channel = """
            {"pk":"b87abb69-d5ed-44c5-8cab-0f7be4ef51b1","name":"SRF 1","hd":true,"src":"udp://@233.50.230.80:5000","canonical_name":"SRF1.ch","logo":"https://api.tv.init7.net/media/logos/1102_SRF1.ch.png","visible":true,"ordernum":1102,"langordernum":1102,"country":"ch","language":"de","has_replay":false,"hls_src":"https://api.tv.init7.net/api/live/?channel=b87abb69-d5ed-44c5-8cab-0f7be4ef51b1","has_hls":true,"changed":"2025-11-05T14:58:23.516437Z"}
            """;
        var c = JsonSerializer.Deserialize<ApiChannel>(channel, Options)!;

        Assert.Equal("b87abb69-d5ed-44c5-8cab-0f7be4ef51b1", c.Pk);
        Assert.Equal("udp://@233.50.230.80:5000", c.Src);
        Assert.True(c.Hd == true);
        Assert.Equal(1102, c.LangOrderNum);
    }

    [Fact]
    public void ToleratesOddChannelFieldTypes()
    {
        const string channel = """{"pk":7,"name":"X","hd":"true","visible":1,"ordernum":"12","langordernum":null,"src":"udp://@233.50.230.9:5000"}""";
        var c = JsonSerializer.Deserialize<ApiChannel>(channel, Options)!;

        Assert.Equal("7", c.Pk);
        Assert.True(c.Hd == true);
        Assert.True(c.Visible == true);
        Assert.Equal(12, c.OrderNum);
        Assert.Null(c.LangOrderNum);
    }

    [Fact]
    public void SkipsProgrammeWithoutChannelObject()
    {
        var item = JsonSerializer.Deserialize<ApiEpgItem>(Json.Replace("\"channel\": { \"pk\": \"17efa6a3-b474-4f4e-90ae-37c8e3d984da\", \"src\": \"udp://@233.50.230.80:5000\", \"name\": \"Das Erste HD\" }", "\"channel\": 5", StringComparison.Ordinal), Options)!;
        Assert.Null(EpgProgram.FromApi(item));
    }

    [Fact]
    public void NewsGetsSeriesIdSoItCanBeRecordedAsSeries()
    {
        var program = EpgProgram.FromApi(JsonSerializer.Deserialize<ApiEpgItem>(Json, Options)!)!;
        var info = ProgramMapper.ToProgramInfo(program, "init7_x", allProgramsAsSeries: true, extendedDescription: true);

        Assert.True(info.IsNews);
        Assert.True(info.IsSeries);
        Assert.False(info.IsMovie);
        Assert.False(string.IsNullOrEmpty(info.SeriesId));
        Assert.Contains("Moderation: Jens Riewa", info.Overview!, StringComparison.Ordinal);
        Assert.Contains("Deutschland", info.Overview!, StringComparison.Ordinal);

        var tomorrow = new EpgProgram { Pk = "2", Title = "Tagesschau ", StartUtc = program.StartUtc.AddDays(1), EndUtc = program.EndUtc.AddDays(1), Categories = new[] { "News" } };
        var next = ProgramMapper.ToProgramInfo(tomorrow, "init7_x", true, true);
        Assert.Equal(info.SeriesId, next.SeriesId);
        Assert.NotEqual(info.ShowId, next.ShowId);
    }

    [Fact]
    public void MovieIsNotSeries()
    {
        var movie = new EpgProgram
        {
            Pk = "3",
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
            Pk = "4",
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

    [Fact]
    public void LiveStreamsOfferNoSubtitles()
    {
        // Jellyfin fails a live playback when a client picks teletext ("no subtitle cache"), so only video and audio are reported.
        var streams = new List<MediaStream>
        {
            new() { Type = MediaStreamType.Video, Index = 0, Codec = "hevc" },
            new() { Type = MediaStreamType.Audio, Index = 1, Codec = "ac3" },
            new() { Type = MediaStreamType.Audio, Index = 2, Codec = "ac3" },
            new() { Type = MediaStreamType.Subtitle, Index = 3, Codec = "dvb_teletext" },
            new() { Type = MediaStreamType.Subtitle, Index = 4, Codec = "dvb_subtitle" },
        };

        var live = MediaInfoService.ForLiveTv(streams);

        Assert.Equal(new[] { 0, 1, 2 }, live.Select(s => s.Index));
    }

    [Fact]
    public void LayoutDropsSubtitlesByDefault()
    {
        var sink = new CollectingSink();
        var processor = new TsStreamProcessor(sink, new TsProcessorOptions(), () => 0);
        foreach (var d in TsTestStream.Typical(10).Datagrams())
        {
            processor.Process(d);
        }

        Assert.Empty(processor.Layout!.Subtitles);
    }
}
