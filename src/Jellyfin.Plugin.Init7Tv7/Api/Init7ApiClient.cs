using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Net;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Init7Tv7.Api;

/// <summary>
/// Client for the public Init7 TV7 endpoints. Access is granted by the client's Init7 IP address.
/// </summary>
public sealed class Init7ApiClient
{
    private const int MaxParallelRequests = 4;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    private static readonly JsonSerializerOptions JsonOptions = LenientJson.CreateOptions();

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<Init7ApiClient> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="Init7ApiClient"/> class.
    /// </summary>
    /// <param name="httpClientFactory">The HTTP client factory.</param>
    /// <param name="logger">The logger.</param>
    public Init7ApiClient(IHttpClientFactory httpClientFactory, ILogger<Init7ApiClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    private static string BaseUrl
    {
        get
        {
            var url = Plugin.Instance?.Configuration.ApiBaseUrl;
            if (string.IsNullOrWhiteSpace(url))
            {
                url = "https://api.tv.init7.net/api/";
            }

            return url.EndsWith('/') ? url : url + "/";
        }
    }

    /// <summary>
    /// Checks whether this connection may use TV7.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The answer, or null if the API could not be reached.</returns>
    public async Task<AllowedResponse?> GetAllowedAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var doc = await GetJsonDocumentAsync(BaseUrl + "v4/allowed/", cancellationToken).ConfigureAwait(false);
            return doc.RootElement.Deserialize<AllowedResponse>(JsonOptions);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "Init7 TV7: access check failed");
            return null;
        }
    }

    /// <summary>
    /// Gets the channels of the API (only those with HLS; the full lineup comes from the M3U).
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The channels.</returns>
    public Task<List<ApiChannel>> GetChannelsAsync(CancellationToken cancellationToken)
        => GetAllPagesAsync<ApiChannel>("tvchannel/", new Dictionary<string, string> { ["lang_order"] = "de" }, 200, cancellationToken);

    /// <summary>
    /// Gets all programmes overlapping the range.
    /// </summary>
    /// <param name="fromUtc">Range start.</param>
    /// <param name="toUtc">Range end.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The programmes.</returns>
    public Task<List<ApiEpgItem>> GetEpgAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken)
        => GetAllPagesAsync<ApiEpgItem>(
            "epg/",
            new Dictionary<string, string>
            {
                ["stop__gte"] = fromUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                ["start__lte"] = toUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            },
            500,
            cancellationToken);

    /// <summary>
    /// Downloads a text file (M3U).
    /// </summary>
    /// <param name="url">The URL.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The text.</returns>
    public async Task<string> GetTextAsync(string url, CancellationToken cancellationToken)
    {
        return await WithRetries(
            async ct =>
            {
                using var request = CreateRequest(url, "text/plain, */*");
                using var response = await _httpClientFactory.CreateClient(NamedClient.Default)
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                    .ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
    }

    private static HttpRequestMessage CreateRequest(string url, string accept)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd(accept);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Jellyfin-Init7Tv7", typeof(Init7ApiClient).Assembly.GetName().Version?.ToString(3) ?? "1.0"));
        return request;
    }

    private static string BuildUrl(string path, IDictionary<string, string> query, int limit, int offset)
    {
        var parts = query
            .Select(kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value))
            .Append("limit=" + limit.ToString(CultureInfo.InvariantCulture))
            .Append("offset=" + offset.ToString(CultureInfo.InvariantCulture));
        return BaseUrl + path + "?" + string.Join('&', parts);
    }

    private async Task<List<T>> GetAllPagesAsync<T>(string path, IDictionary<string, string> query, int pageSize, CancellationToken cancellationToken)
    {
        var (count, first) = await GetPageAsync<T>(BuildUrl(path, query, pageSize, 0), cancellationToken).ConfigureAwait(false);
        var result = new List<T>(Math.Max(count, first.Count));
        result.AddRange(first);
        if (count <= pageSize)
        {
            return result;
        }

        var offsets = new List<int>();
        for (int offset = pageSize; offset < count; offset += pageSize)
        {
            offsets.Add(offset);
        }

        var pages = new List<T>[offsets.Count];
        using var gate = new SemaphoreSlim(MaxParallelRequests);
        var tasks = offsets.Select(async (offset, index) =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var (_, items) = await GetPageAsync<T>(BuildUrl(path, query, pageSize, offset), cancellationToken).ConfigureAwait(false);
                pages[index] = items;
            }
            finally
            {
                gate.Release();
            }
        });
        await Task.WhenAll(tasks).ConfigureAwait(false);

        foreach (var page in pages)
        {
            result.AddRange(page);
        }

        return result;
    }

    private async Task<(int Count, List<T> Items)> GetPageAsync<T>(string url, CancellationToken cancellationToken)
    {
        using var doc = await GetJsonDocumentAsync(url, cancellationToken).ConfigureAwait(false);
        var root = doc.RootElement;
        JsonElement results;
        int count;
        if (root.ValueKind == JsonValueKind.Array)
        {
            results = root;
            count = root.GetArrayLength();
        }
        else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("results", out results) && results.ValueKind == JsonValueKind.Array)
        {
            count = root.TryGetProperty("count", out var c) && c.TryGetInt32(out int n) ? n : results.GetArrayLength();
        }
        else
        {
            throw new InvalidDataException("Unexpected answer from the Init7 API (no result list): " + Shorten(root.GetRawText()));
        }

        var items = new List<T>();
        int skipped = 0;
        string? firstError = null;
        foreach (var element in results.EnumerateArray())
        {
            try
            {
                var item = element.Deserialize<T>(JsonOptions);
                if (item is not null)
                {
                    items.Add(item);
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or NotSupportedException)
            {
                skipped++;
                firstError ??= ex.Message + " / " + Shorten(element.GetRawText());
            }
        }

        if (skipped > 0)
        {
            _logger.LogWarning("Init7 TV7: {Skipped} of {Total} entries of {Path} could not be read, e.g. {Error}", skipped, skipped + items.Count, PathOf(url), firstError);
        }

        return (count, items);
    }

    private static string Shorten(string text) => text.Length <= 300 ? text : text[..300] + "…";

    private static string PathOf(string url)
    {
        int q = url.IndexOf('?', StringComparison.Ordinal);
        return q < 0 ? url : url[..q];
    }

    private async Task<JsonDocument> GetJsonDocumentAsync(string url, CancellationToken cancellationToken)
    {
        return await WithRetries(
            async ct =>
            {
                using var request = CreateRequest(url, "application/json");
                using var response = await _httpClientFactory.CreateClient(NamedClient.Default)
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                    .ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using (stream.ConfigureAwait(false))
                {
                    return await JsonDocument.ParseAsync(stream, default, ct).ConfigureAwait(false);
                }
            },
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<T> WithRetries<T>(Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken)
    {
        for (int attempt = 0; ; attempt++)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(RequestTimeout);
            try
            {
                return await action(timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (attempt < 2 && !cancellationToken.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                _logger.LogDebug(ex, "Init7 TV7: request failed, retrying");
                await Task.Delay(TimeSpan.FromSeconds(1 + attempt), cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
