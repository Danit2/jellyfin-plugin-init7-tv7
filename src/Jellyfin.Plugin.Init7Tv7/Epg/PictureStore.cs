using System;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Init7Tv7.Catalog;
using MediaBrowser.Common.Net;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Init7Tv7.Epg;

/// <summary>
/// Keeps the programme pictures of an optional XMLTV source (URL or file, plain or gzip). Init7's guide
/// itself has no pictures; the source is read again every 12 hours.
/// </summary>
public sealed class PictureStore : IDisposable
{
    private const long MaxBytes = 400L * 1024 * 1024;
    private static readonly TimeSpan RefreshAfter = TimeSpan.FromHours(12);
    private static readonly TimeSpan RetryAfter = TimeSpan.FromHours(1);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ChannelCatalog _catalog;
    private readonly ILogger<PictureStore> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private PictureIndex _index = PictureIndex.Empty;
    private string? _source;
    private DateTime _loadedUtc = DateTime.MinValue;
    private DateTime _failedUtc = DateTime.MinValue;
    private string? _failedSource;

    /// <summary>
    /// Initializes a new instance of the <see cref="PictureStore"/> class.
    /// </summary>
    /// <param name="httpClientFactory">The HTTP client factory.</param>
    /// <param name="catalog">The channel catalog.</param>
    /// <param name="logger">The logger.</param>
    public PictureStore(IHttpClientFactory httpClientFactory, ChannelCatalog catalog, ILogger<PictureStore> logger)
    {
        _httpClientFactory = httpClientFactory;
        _catalog = catalog;
        _logger = logger;
    }

    /// <summary>Gets the current pictures.</summary>
    public PictureIndex Index => _index;

    /// <summary>Gets when the pictures were loaded.</summary>
    public DateTime LoadedUtc => _loadedUtc;

    /// <summary>Gets the last error, if loading failed.</summary>
    public string? Error { get; private set; }

    /// <summary>
    /// Finds the picture of a programme.
    /// </summary>
    /// <param name="key">The channel key.</param>
    /// <param name="startUtc">The start.</param>
    /// <param name="title">The title.</param>
    /// <returns>The URL, or null.</returns>
    public string? Find(string key, DateTime startUtc, string? title) => _index.Find(key, startUtc, title);

    /// <summary>
    /// Makes the next request load the source again.
    /// </summary>
    public void Invalidate()
    {
        _loadedUtc = DateTime.MinValue;
        _failedUtc = DateTime.MinValue;
    }

    /// <summary>
    /// Loads the pictures if a source is set and they are missing or older than 12 hours.
    /// Never throws; problems are logged and shown on the status page.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    public Task EnsureLoadedAsync(CancellationToken cancellationToken)
    {
        var config = Plugin.Instance?.Configuration;
        return EnsureLoadedAsync(config?.PictureXmltvUrl, Math.Clamp(config?.EpgDays ?? 4, 1, 14), cancellationToken);
    }

    /// <summary>
    /// Loads the pictures from a source if they are missing or older than 12 hours.
    /// </summary>
    /// <param name="source">The source, or null for none.</param>
    /// <param name="days">Days of guide to keep pictures for.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    internal async Task EnsureLoadedAsync(string? source, int days, CancellationToken cancellationToken)
    {
        source = source?.Trim();
        if (string.IsNullOrEmpty(source))
        {
            if (_source is not null || _index.Count > 0)
            {
                _index = PictureIndex.Empty;
                _source = null;
                _loadedUtc = DateTime.MinValue;
            }

            Error = null;
            return;
        }

        if (!NeedsLoad(source, DateTime.UtcNow))
        {
            return;
        }

        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = DateTime.UtcNow;
            if (!NeedsLoad(source, now))
            {
                return;
            }

            var channels = await _catalog.GetChannelsAsync(false, cancellationToken).ConfigureAwait(false);
            var started = DateTime.UtcNow;
            using var stream = await OpenAsync(source, cancellationToken).ConfigureAwait(false);
            var index = await Task.Run(() => PictureIndex.Parse(stream, channels, now - TimeSpan.FromDays(1), now + TimeSpan.FromDays(days + 1)), cancellationToken).ConfigureAwait(false);

            _index = index;
            _source = source;
            _loadedUtc = now;
            _failedSource = null;
            Error = null;
            if (index.Channels == 0)
            {
                Error = "Kein Sender der Datei passt zu einem Init7-Sender.";
                _logger.LogWarning("Init7 TV7: no channel of the picture source {Source} matches an Init7 channel", Describe(source));
            }
            else
            {
                _logger.LogInformation(
                    "Init7 TV7: programme pictures loaded from {Source}: {Pictures} programmes on {Channels} channels in {Ms} ms",
                    Describe(source),
                    index.Count,
                    index.Channels,
                    (long)(DateTime.UtcNow - started).TotalMilliseconds);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _failedSource = source;
            _failedUtc = DateTime.UtcNow;
            Error = ex.Message;
            _logger.LogWarning(ex, "Init7 TV7: could not load the programme pictures from {Source}, next try in an hour", Describe(source));
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose() => _lock.Dispose();

    /// <summary>
    /// Wraps a stream in a gzip decoder if it starts with the gzip signature.
    /// </summary>
    /// <param name="stream">A seekable stream.</param>
    /// <returns>The stream to read XML from.</returns>
    internal static Stream Decompress(Stream stream)
    {
        var head = new byte[2];
        int read = stream.Read(head, 0, 2);
        stream.Seek(-read, SeekOrigin.Current);
        return read == 2 && head[0] == 0x1F && head[1] == 0x8B
            ? new GZipStream(stream, CompressionMode.Decompress, leaveOpen: false)
            : stream;
    }

    private static string Describe(string source)
    {
        int query = source.IndexOf('?', StringComparison.Ordinal);
        return query > 0 ? source[..query] : source;
    }

    private bool NeedsLoad(string source, DateTime now)
    {
        if (string.Equals(source, _failedSource, StringComparison.Ordinal) && now - _failedUtc < RetryAfter)
        {
            return false;
        }

        return !string.Equals(source, _source, StringComparison.Ordinal) || now - _loadedUtc >= RefreshAfter;
    }

    private async Task<Stream> OpenAsync(string source, CancellationToken cancellationToken)
    {
        if (source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || source.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            using var response = await _httpClientFactory.CreateClient(NamedClient.Default)
                .GetAsync(new Uri(source), HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > MaxBytes)
            {
                throw new InvalidDataException("The picture source is larger than 400 MB.");
            }

            var buffer = new MemoryStream();
            var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (body.ConfigureAwait(false))
            {
                var chunk = new byte[81920];
                int n;
                while ((n = await body.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    if (buffer.Length + n > MaxBytes)
                    {
                        throw new InvalidDataException("The picture source is larger than 400 MB.");
                    }

                    buffer.Write(chunk, 0, n);
                }
            }

            buffer.Position = 0;
            return Decompress(buffer);
        }

        var path = source.StartsWith("file://", StringComparison.OrdinalIgnoreCase) ? new Uri(source).LocalPath : source;
        if (!Path.IsPathRooted(path) || !File.Exists(path))
        {
            throw new FileNotFoundException("Picture source not found. Use an http(s) address or the full path of a file.", path);
        }

        return Decompress(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: false));
    }
}
