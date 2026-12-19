using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.Init7Tv7.Api;
using Jellyfin.Plugin.Init7Tv7.Catalog;
using Xunit;

namespace Jellyfin.Plugin.Init7Tv7.Tests;

public class LineupBuilderTests
{
    private const string M3u = "#EXTM3U\n"
        + "#EXTINF:-1 tvg-name=\"TF1.fr\" group-title=\"fr\",TF 1\nudp://@233.50.230.10:5000\n"
        + "#EXTINF:-1 tvg-name=\"SRF1.ch\" tvg-logo=\"https://x/srf1.png\" group-title=\"de\",SRF 1 HD\nudp://@233.50.230.80:5000\n"
        + "#EXTINF:-1 tvg-name=\"BBCWorld.uk\" group-title=\"world\",BBC World\nudp://@233.50.230.90:5000\n"
        + "#EXTINF:-1 tvg-name=\"SRF1.ch\" group-title=\"de\",SRF 1 HD (dup)\nudp://@233.50.230.80:5000\n";

    private const string Fhd = "#EXTM3U\n#EXTINF:-1 tvg-name=\"SRF1.ch\",SRF 1 FHD\nudp://@233.50.230.1:5000\n";

    private static readonly List<ApiChannel> Api = new()
    {
        new ApiChannel { Pk = "1", Name = "SRF 1 HD", Src = "udp://@233.50.230.80:5000", Logo = "https://api/srf1.png", Hd = true, Language = "de" },
        new ApiChannel { Pk = "2", Name = "Only API", Src = "udp://@233.50.230.99:5000", Language = "de" },
    };

    [Fact]
    public void BuildsLineupWithLanguageOrderAndFhd()
    {
        var list = LineupBuilder.Build(M3u, Api, Fhd, LineupOptions.From("Replace", "de,fr,it,en", string.Empty));

        Assert.Equal(new[] { "SRF 1 HD", "Only API", "TF 1", "BBC World" }, list.Select(c => c.Name).ToArray());
        Assert.Equal(new[] { "1", "2", "3", "4" }, list.Select(c => c.Number).ToArray());

        var srf = list[0];
        Assert.Equal("init7_233.50.230.80_5000", srf.Id);
        Assert.Equal("233.50.230.80:5000", srf.Key);
        Assert.Equal("233.50.230.1:5000", srf.StreamAddress);
        Assert.True(srf.IsFhd);
        Assert.Equal("https://x/srf1.png", srf.Logo);
    }

    [Fact]
    public void SeparateFhdAddsChannel()
    {
        var list = LineupBuilder.Build(M3u, Api, Fhd, LineupOptions.From("Separate", string.Empty, string.Empty));
        var fhd = list.Single(c => c.IsFhd);

        Assert.Equal("SRF 1 HD FHD", fhd.Name);
        Assert.Equal("233.50.230.80:5000", fhd.Key);
        Assert.Equal("init7_233.50.230.80_5000_fhd", fhd.Id);
        Assert.Equal(5, list.Count);
        Assert.Equal("233.50.230.80:5000", list.Single(c => c.Id == "init7_233.50.230.80_5000").StreamAddress);
    }

    [Fact]
    public void OffKeepsRegularStream()
    {
        var list = LineupBuilder.Build(M3u, Api, Fhd, LineupOptions.From("Off", string.Empty, string.Empty));

        Assert.DoesNotContain(list, c => c.IsFhd);
        Assert.Equal("TF 1", list[0].Name);
    }

    [Fact]
    public void HidesWorldGroup()
    {
        var list = LineupBuilder.Build(M3u, Api, Fhd, LineupOptions.From("Replace", string.Empty, "world"));

        Assert.DoesNotContain(list, c => c.Name == "BBC World");
    }

    [Fact]
    public void WorksWithoutM3u()
    {
        var list = LineupBuilder.Build(string.Empty, Api, string.Empty, LineupOptions.From("Replace", "de", string.Empty));

        Assert.Equal(2, list.Count);
        Assert.Equal("https://api/srf1.png", list[0].Logo);
    }
}
