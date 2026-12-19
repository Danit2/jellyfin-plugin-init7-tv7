using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Init7Tv7.Api;
using Jellyfin.Plugin.Init7Tv7.Epg;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Init7Tv7.Tests;

public class ApiClientTests
{
    [Fact]
    public async Task GuideStoreServesProgrammesWithUuidKeys()
    {
        var api = new Init7ApiClient(new Factory(new FakeEpgApi()), NullLogger<Init7ApiClient>.Instance);
        var store = new EpgStore(api, NullLogger<EpgStore>.Instance);
        var start = DateTime.UtcNow.AddHours(-1);

        var programmes = await store.GetProgramsAsync("233.50.230.80:5000", start, start.AddDays(14), CancellationToken.None);

        Assert.True(programmes.Count > 100, "programmes: " + programmes.Count);
        Assert.All(programmes, p => Assert.Contains("-", p.Pk, StringComparison.Ordinal));
        Assert.Equal(programmes.Count, programmes.Select(p => p.Pk).Distinct().Count());
        Assert.True(programmes.Zip(programmes.Skip(1)).All(x => x.First.StartUtc <= x.Second.StartUtc));
    }

    [Fact]
    public async Task OneBrokenEntryDoesNotDropThePage()
    {
        var api = new Init7ApiClient(new Factory(new FakeEpgApi { BreakEvery = 5 }), NullLogger<Init7ApiClient>.Instance);
        var now = DateTime.UtcNow;

        var items = await api.GetEpgAsync(now, now.AddHours(12), CancellationToken.None);

        Assert.True(items.Count > 0);
        Assert.All(items, i => Assert.NotNull(i.Timeslot));
    }

    [Fact]
    public async Task ReadsPlainArrayAnswer()
    {
        var api = new Init7ApiClient(new Factory(new FakeEpgApi { PlainArray = true }), NullLogger<Init7ApiClient>.Instance);
        var now = DateTime.UtcNow;

        var items = await api.GetEpgAsync(now, now.AddHours(12), CancellationToken.None);

        Assert.True(items.Count > 0);
    }

    private sealed class Factory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;

        public Factory(HttpMessageHandler handler) => _handler = handler;

        public HttpClient CreateClient(string name) => new(_handler, false);
    }

    /// <summary>
    /// Answers <c>epg/</c> like Init7: Django paging, UUID keys, nested channel objects.
    /// </summary>
    private sealed class FakeEpgApi : HttpMessageHandler
    {
        private static readonly string[] Sources = { "udp://@233.50.230.80:5000", "udp://@233.50.230.212:5000" };

        public int BreakEvery { get; init; }

        public bool PlainArray { get; init; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var query = ParseQuery(request.RequestUri!.Query);
            var from = DateTime.Parse(query["stop__gte"], CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);
            var to = DateTime.Parse(query["start__lte"], CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);
            int limit = int.Parse(query["limit"], CultureInfo.InvariantCulture);
            int offset = int.Parse(query["offset"], CultureInfo.InvariantCulture);

            var all = new List<string>();
            var t0 = DateTime.UtcNow.Date.AddDays(-1);
            for (int c = 0; c < Sources.Length; c++)
            {
                for (int k = 0; k < 6 * 48; k++)
                {
                    var s = t0.AddMinutes(30 * k);
                    var e = s.AddMinutes(30);
                    if (e < from || s > to)
                    {
                        continue;
                    }

                    string pk = new Guid(c, (short)(k >> 16), (short)k, new byte[8]).ToString();
                    bool broken = BreakEvery > 0 && all.Count % BreakEvery == 0;
                    string timeslot = broken
                        ? "\"broken\""
                        : "{\"lower\":\"" + s.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) + "\",\"upper\":\"" + e.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) + "\",\"bounds\":\"[)\"}";
                    all.Add("{\"pk\":\"" + pk + "\",\"timeslot\":" + timeslot + ",\"title\":\"Show " + k + "\",\"sub_title\":null,\"desc\":\"\",\"categories\":[\"News\"],\"country\":\"CH\",\"rating\":null,\"rating_system\":null,\"credits\":[],\"icons\":[],\"subtitles\":false,\"channel\":{\"pk\":\"" + Guid.NewGuid() + "\",\"name\":\"C\",\"src\":\"" + Sources[c] + "\",\"language\":\"de\"}}");
                }
            }

            var page = string.Join(",", all.Skip(offset).Take(limit));
            string body = PlainArray
                ? "[" + string.Join(",", all) + "]"
                : "{\"count\":" + all.Count + ",\"next\":null,\"previous\":null,\"results\":[" + page + "]}";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }

        private static Dictionary<string, string> ParseQuery(string query)
            => query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Split('=', 2))
                .ToDictionary(p => Uri.UnescapeDataString(p[0]), p => p.Length > 1 ? Uri.UnescapeDataString(p[1]) : string.Empty);
    }
}
