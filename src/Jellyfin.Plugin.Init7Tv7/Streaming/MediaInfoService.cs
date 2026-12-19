using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Init7Tv7.Streaming.Ts;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Init7Tv7.Streaming;

/// <summary>
/// Media info of an opened channel.
/// </summary>
public sealed class LiveMediaInfo
{
    /// <summary>Gets or sets the streams with real indexes and labels.</summary>
    public List<MediaStream> Streams { get; set; } = new();

    /// <summary>Gets or sets the total bitrate in bit/s.</summary>
    public int? Bitrate { get; set; }

    /// <summary>Gets or sets a value indicating whether it came from the cache.</summary>
    public bool FromCache { get; set; }
}

/// <summary>
/// Reads the media info of a channel with ffprobe on a short clean sample (starting at a key frame) instead of
/// Jellyfin's live probe, which waits three seconds first and keeps only one audio track. Results are cached per
/// channel, stream layout and picture format, so later starts need no probe at all.
/// </summary>
public sealed class MediaInfoService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        IgnoreReadOnlyProperties = true,
        WriteIndented = false,
    };

    private readonly IServiceProvider _services;
    private readonly IApplicationPaths _paths;
    private readonly ILogger<MediaInfoService> _logger;
    private readonly ConcurrentDictionary<string, CacheEntry> _cache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> _bitrates = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _probeLocks = new(StringComparer.Ordinal);
    private int _loaded;
    private int _saveRequested;

    /// <summary>
    /// Initializes a new instance of the <see cref="MediaInfoService"/> class.
    /// </summary>
    /// <param name="services">The service provider (the encoder is resolved lazily).</param>
    /// <param name="paths">The application paths.</param>
    /// <param name="logger">The logger.</param>
    public MediaInfoService(IServiceProvider services, IApplicationPaths paths, ILogger<MediaInfoService> logger)
    {
        _services = services;
        _paths = paths;
        _logger = logger;
    }

    /// <summary>Gets the number of cached entries.</summary>
    public int CachedCount
    {
        get
        {
            EnsureLoaded();
            return _cache.Count;
        }
    }

    private static string CachePath => Path.Combine(Plugin.Instance?.DataFolderPath ?? Path.GetTempPath(), "mediainfo-cache.json");

    /// <summary>
    /// Gets the last known bitrate of a stream address.
    /// </summary>
    /// <param name="address">The stream address.</param>
    /// <returns>Bit/s or null.</returns>
    public int? GetKnownBitrate(string address)
    {
        EnsureLoaded();
        return _bitrates.TryGetValue(address, out var b) && b > 0 ? (int)Math.Min(b, int.MaxValue) : null;
    }

    /// <summary>
    /// Remembers the bitrate measured for a stream address.
    /// </summary>
    /// <param name="address">The stream address.</param>
    /// <param name="bitrate">Bit/s.</param>
    public void RememberBitrate(string address, long bitrate)
    {
        if (bitrate <= 0)
        {
            return;
        }

        _bitrates.AddOrUpdate(address, bitrate, (_, old) => (long)((old * 0.5) + (bitrate * 0.5)));
        _ = SaveAsync();
    }

    /// <summary>
    /// Gets the newest cached streams of a stream address (for media sources before opening).
    /// </summary>
    /// <param name="address">The stream address.</param>
    /// <returns>Copies of the streams, or null.</returns>
    public List<MediaStream>? GetLatestStreams(string address)
    {
        EnsureLoaded();
        var entry = _cache.Values
            .Where(e => string.Equals(e.Address, address, StringComparison.Ordinal))
            .OrderByDescending(e => e.CreatedUtc)
            .FirstOrDefault();
        return entry is null ? null : Deserialize(entry.StreamsJson);
    }

    /// <summary>
    /// Drops all cached media info.
    /// </summary>
    public void Clear()
    {
        EnsureLoaded();
        _cache.Clear();
        _ = SaveAsync();
    }

    /// <summary>
    /// Gets the media info of a running receiver, from the cache or by probing.
    /// </summary>
    /// <param name="receiver">The receiver (output already started).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The media info, or null if it could not be read (Jellyfin then probes itself).</returns>
    public async Task<LiveMediaInfo?> GetAsync(MulticastReceiver receiver, CancellationToken cancellationToken)
    {
        EnsureLoaded();
        var config = Plugin.Instance?.Configuration;
        double probeSeconds = Math.Clamp(config?.ProbeSeconds ?? 1.5, 0.5, 10);
        int cacheHours = Math.Max(0, config?.ProbeCacheHours ?? 720);

        var layout = receiver.Processor.Layout;
        if (layout is null)
        {
            return null;
        }

        // The sequence header of the first key frame is read as soon as the next frame starts.
        for (int i = 0; i < 20 && receiver.Processor.Fingerprint is null && layout.VideoPid >= 0; i++)
        {
            await Task.Delay(25, cancellationToken).ConfigureAwait(false);
        }

        var fingerprint = receiver.Processor.Fingerprint;
        bool cacheable = cacheHours > 0 && (fingerprint is not null || layout.VideoPid < 0);
        var key = string.Join('|', receiver.Key, layout.Signature, fingerprint?.ToString() ?? "-");

        if (cacheable && _cache.TryGetValue(key, out var hit) && DateTime.UtcNow - hit.CreatedUtc < TimeSpan.FromHours(cacheHours))
        {
            var streams = Deserialize(hit.StreamsJson);
            if (streams is not null)
            {
                _logger.LogDebug("Init7 TV7: media info of {Name} from cache", receiver.Name);
                return new LiveMediaInfo
                {
                    Streams = streams,
                    Bitrate = GetKnownBitrate(receiver.Key) ?? hit.Bitrate,
                    FromCache = true,
                };
            }
        }

        var gate = _probeLocks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (cacheable && _cache.TryGetValue(key, out hit) && DateTime.UtcNow - hit.CreatedUtc < TimeSpan.FromHours(cacheHours))
            {
                var cached = Deserialize(hit.StreamsJson);
                if (cached is not null)
                {
                    return new LiveMediaInfo { Streams = cached, Bitrate = GetKnownBitrate(receiver.Key) ?? hit.Bitrate, FromCache = true };
                }
            }

            var result = await ProbeAsync(receiver, layout, probeSeconds, cancellationToken).ConfigureAwait(false);
            if (result is not null && cacheable)
            {
                _cache[key] = new CacheEntry
                {
                    Key = key,
                    Address = receiver.Key,
                    CreatedUtc = DateTime.UtcNow,
                    Bitrate = result.Bitrate,
                    StreamsJson = JsonSerializer.Serialize(result.Streams, JsonOptions),
                };
                _ = SaveAsync();
            }

            return result;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Applies plugin labels to probed streams: languages, titles for accessibility tracks, default track.
    /// </summary>
    /// <param name="streams">The probed streams.</param>
    /// <param name="layout">The stream layout the sample was written with.</param>
    public static void Label(IReadOnlyList<MediaStream> streams, PmtLayout layout)
    {
        var audio = streams.Where(s => s.Type == MediaStreamType.Audio).OrderBy(s => s.Index).ToList();
        if (audio.Count == layout.Audio.Count)
        {
            for (int i = 0; i < audio.Count; i++)
            {
                var stream = audio[i];
                var es = layout.Audio[i];
                if (IsRealLanguage(es.Language))
                {
                    stream.Language = es.Language;
                }

                stream.Title = es.Purpose switch
                {
                    AudioPurpose.AudioDescription => "Audiodeskription",
                    AudioPurpose.CleanAudio => "Klare Sprache",
                    AudioPurpose.SpokenSubtitles => "Gesprochene Untertitel",
                    AudioPurpose.MusicAndEffects => "Musik und Effekte",
                    _ => stream.Title,
                };
                stream.IsHearingImpaired = es.Purpose == AudioPurpose.CleanAudio;
                stream.IsDefault = i == 0;
            }
        }
        else if (audio.Count > 0)
        {
            audio[0].IsDefault = true;
        }

        var subtitles = streams.Where(s => s.Type == MediaStreamType.Subtitle).OrderBy(s => s.Index).ToList();
        foreach (var s in subtitles)
        {
            if (string.IsNullOrEmpty(s.Title) && string.Equals(s.Codec, "dvb_teletext", StringComparison.OrdinalIgnoreCase))
            {
                s.Title = "Videotext";
            }

            s.IsDefault = false;
        }
    }

    private static bool IsRealLanguage(string code)
        => code.Length == 3 && code is not ("und" or "mis" or "mul" or "zxx" or "nar" or "qaa" or "qks" or "qad" or "orj");

    /// <summary>
    /// Keeps only video and audio. Jellyfin cannot extract DVB subtitles or teletext from a live stream
    /// and fails the playback when a client selects one, so they are not offered. They come last in the
    /// stream layout, so the indexes of the remaining streams stay valid.
    /// </summary>
    /// <param name="streams">The probed streams.</param>
    /// <returns>The streams to report.</returns>
    public static List<MediaStream> ForLiveTv(IEnumerable<MediaStream> streams)
        => streams.Where(s => s.Type is MediaStreamType.Video or MediaStreamType.Audio).OrderBy(s => s.Index).ToList();

    private static List<MediaStream>? Deserialize(string json)
    {
        try
        {
            var streams = JsonSerializer.Deserialize<List<MediaStream>>(json, JsonOptions);
            return streams is null ? null : ForLiveTv(streams);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<LiveMediaInfo?> ProbeAsync(MulticastReceiver receiver, PmtLayout layout, double probeSeconds, CancellationToken cancellationToken)
    {
        var started = DateTime.UtcNow;
        await receiver.WaitForOutputAsync(TimeSpan.FromSeconds(probeSeconds), cancellationToken).ConfigureAwait(false);

        var buffer = receiver.Buffer;
        long to = buffer.Position;
        long bitrate = receiver.AverageBitrate;
        long wanted = bitrate > 0 ? (long)(bitrate / 8.0 * probeSeconds) : 0;
        long from = wanted > 0 ? buffer.GetRandomAccessAtOrBefore(to - wanted) : -1;
        if (from < 0)
        {
            from = buffer.GetOldestRandomAccess();
        }

        if (from < 0 || to - from < 16 * TsStreamProcessor.PacketSize)
        {
            return null;
        }

        Directory.CreateDirectory(_paths.TempDirectory);
        var file = Path.Combine(_paths.TempDirectory, "init7-probe-" + Guid.NewGuid().ToString("N") + ".ts");
        try
        {
            var output = File.Create(file);
            await using (output.ConfigureAwait(false))
            {
                buffer.CopyRange(from, to, output);
            }

            var source = new MediaSourceInfo
            {
                Id = Guid.NewGuid().ToString("N"),
                Path = file,
                Protocol = MediaProtocol.File,
                Container = "ts",
                IsInfiniteStream = false,
                SupportsProbing = true,
                AnalyzeDurationMs = (int)(probeSeconds * 1000),
            };

            var encoder = _services.GetRequiredService<IMediaEncoder>();
            var info = await encoder.GetMediaInfo(
                new MediaInfoRequest
                {
                    MediaSource = source,
                    MediaType = DlnaProfileType.Video,
                    ExtractChapters = false,
                },
                cancellationToken).ConfigureAwait(false);

            var streams = info.MediaStreams?.ToList() ?? new List<MediaStream>();
            if (streams.Count == 0 || (layout.VideoPid >= 0 && !streams.Any(s => s.Type == MediaStreamType.Video)))
            {
                _logger.LogWarning("Init7 TV7: probe of {Name} found no usable streams", receiver.Name);
                return null;
            }

            streams = ForLiveTv(streams);
            Label(streams, layout);

            int? total = bitrate > 0 ? (int)Math.Min(bitrate, int.MaxValue) : info.Bitrate;
            var video = streams.FirstOrDefault(s => s.Type == MediaStreamType.Video);
            if (video is not null && video.BitRate is null && total is not null)
            {
                int audioSum = streams.Where(s => s.Type == MediaStreamType.Audio).Sum(s => s.BitRate ?? 0);
                video.BitRate = Math.Max(500_000, total.Value - audioSum);
            }

            _logger.LogInformation(
                "Init7 TV7: media info of {Name} read in {Ms} ms: {Video}, {Audio} audio tracks",
                receiver.Name,
                (int)(DateTime.UtcNow - started).TotalMilliseconds,
                video is null ? "no video" : string.Create(CultureInfo.InvariantCulture, $"{video.Codec} {video.Width}x{video.Height}{(video.IsInterlaced ? "i" : "p")}"),
                streams.Count(s => s.Type == MediaStreamType.Audio));

            return new LiveMediaInfo { Streams = streams, Bitrate = total, FromCache = false };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Init7 TV7: probe of {Name} failed, Jellyfin will probe the stream itself", receiver.Name);
            return null;
        }
        finally
        {
            try
            {
                File.Delete(file);
            }
            catch (IOException)
            {
            }
        }
    }

    private void EnsureLoaded()
    {
        if (Interlocked.Exchange(ref _loaded, 1) == 1)
        {
            return;
        }

        try
        {
            if (!File.Exists(CachePath))
            {
                return;
            }

            var data = JsonSerializer.Deserialize<CacheFile>(File.ReadAllText(CachePath), JsonOptions);
            if (data is null)
            {
                return;
            }

            foreach (var e in data.Entries)
            {
                _cache[e.Key] = e;
            }

            foreach (var (address, bitrate) in data.Bitrates)
            {
                _bitrates[address] = bitrate;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Init7 TV7: media info cache could not be read");
        }
    }

    private async Task SaveAsync()
    {
        Interlocked.Exchange(ref _saveRequested, 1);
        if (!await _saveLock.WaitAsync(0).ConfigureAwait(false))
        {
            return; // the running save picks up the request
        }

        try
        {
            while (Interlocked.Exchange(ref _saveRequested, 0) == 1)
            {
                await Task.Delay(500).ConfigureAwait(false);
                var data = new CacheFile
                {
                    Entries = _cache.Values.ToList(),
                    Bitrates = new Dictionary<string, long>(_bitrates, StringComparer.Ordinal),
                };
                Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
                var tmp = CachePath + ".tmp";
                await File.WriteAllTextAsync(tmp, JsonSerializer.Serialize(data, JsonOptions)).ConfigureAwait(false);
                File.Move(tmp, CachePath, true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Init7 TV7: media info cache could not be saved");
        }
        finally
        {
            _saveLock.Release();
        }
    }

    private sealed class CacheEntry
    {
        public string Key { get; set; } = string.Empty;

        public string Address { get; set; } = string.Empty;

        public DateTime CreatedUtc { get; set; }

        public int? Bitrate { get; set; }

        public string StreamsJson { get; set; } = "[]";
    }

    private sealed class CacheFile
    {
        public List<CacheEntry> Entries { get; set; } = new();

        public Dictionary<string, long> Bitrates { get; set; } = new();
    }
}
