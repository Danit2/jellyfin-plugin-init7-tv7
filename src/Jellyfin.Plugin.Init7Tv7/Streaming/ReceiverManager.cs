using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Init7Tv7.Streaming;

/// <summary>
/// Status of one receiver for the settings page.
/// </summary>
public sealed class ReceiverStatus
{
    /// <summary>Gets or sets the channel name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the stream address.</summary>
    public string Address { get; set; } = string.Empty;

    /// <summary>Gets or sets the number of open live streams using it.</summary>
    public int Users { get; set; }

    /// <summary>Gets or sets a value indicating whether it is only kept warm.</summary>
    public bool Warm { get; set; }

    /// <summary>Gets or sets the current bitrate in kbit/s.</summary>
    public long BitrateKbit { get; set; }

    /// <summary>Gets or sets lost packets (continuity errors).</summary>
    public long ContinuityErrors { get; set; }

    /// <summary>Gets or sets packets with transport errors.</summary>
    public long TransportErrors { get; set; }

    /// <summary>Gets or sets how often readers had to skip.</summary>
    public long ReaderSkips { get; set; }

    /// <summary>Gets or sets rejoins.</summary>
    public int Rejoins { get; set; }

    /// <summary>Gets or sets the number of reception gaps with lost data.</summary>
    public long Gaps { get; set; }

    /// <summary>Gets or sets the seconds removed from the timeline to bridge gaps.</summary>
    public double BridgedSeconds { get; set; }

    /// <summary>Gets or sets the time to the first key frame in ms.</summary>
    public long StartLatencyMs { get; set; }

    /// <summary>Gets or sets the uptime in seconds.</summary>
    public long UptimeSeconds { get; set; }

    /// <summary>Gets or sets the video format.</summary>
    public string Video { get; set; } = string.Empty;

    /// <summary>Gets or sets the number of audio tracks.</summary>
    public int AudioTracks { get; set; }

    /// <summary>Gets or sets the effective socket buffer in KiB.</summary>
    public int SocketBufferKib { get; set; }
}

/// <summary>
/// Shares one receiver per multicast group between all live streams and keeps recently used groups
/// joined for a while, so switching back to a channel is instant.
/// </summary>
public sealed class ReceiverManager : IDisposable
{
    private readonly object _lock = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<ReceiverManager> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ReceiverManager"/> class.
    /// </summary>
    /// <param name="loggerFactory">The logger factory.</param>
    public ReceiverManager(ILoggerFactory loggerFactory)
    {
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<ReceiverManager>();
    }

    /// <summary>Raised when a receiver is about to stop (to remember its bitrate).</summary>
    public event EventHandler<MulticastReceiver>? ReceiverStopping;

    /// <summary>
    /// Gets a running receiver for a stream address, starting one if needed.
    /// </summary>
    /// <param name="address">The stream address ("group:port").</param>
    /// <param name="name">Display name.</param>
    /// <param name="options">Options for a new receiver.</param>
    /// <returns>The receiver.</returns>
    public MulticastReceiver Acquire(string address, string name, ReceiverOptions options)
    {
        lock (_lock)
        {
            if (_entries.TryGetValue(address, out var entry))
            {
                if (!entry.Receiver.IsStopped)
                {
                    entry.Timer?.Dispose();
                    entry.Timer = null;
                    entry.Users++;
                    _logger.LogDebug("Init7 TV7: reusing receiver {Address} ({Users} users)", address, entry.Users);
                    return entry.Receiver;
                }

                _entries.Remove(address);
            }

            var receiver = new MulticastReceiver(address, name, ParseEndpoint(address), options, _loggerFactory.CreateLogger<MulticastReceiver>());
            receiver.Start();
            _entries[address] = new Entry(receiver) { Users = 1 };
            return receiver;
        }
    }

    /// <summary>
    /// Releases a receiver. It stays joined for <paramref name="keepAliveSeconds"/> unless another channel needs the slot.
    /// </summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="keepAliveSeconds">Keep alive time.</param>
    /// <param name="maxWarm">Maximum number of idle receivers.</param>
    public void Release(MulticastReceiver receiver, int keepAliveSeconds, int maxWarm)
    {
        var toStop = new List<MulticastReceiver>();
        lock (_lock)
        {
            if (!_entries.TryGetValue(receiver.Key, out var entry) || !ReferenceEquals(entry.Receiver, receiver))
            {
                toStop.Add(receiver);
            }
            else
            {
                entry.Users = Math.Max(0, entry.Users - 1);
                if (entry.Users == 0)
                {
                    if (keepAliveSeconds <= 0 || maxWarm <= 0 || receiver.IsStopped)
                    {
                        _entries.Remove(receiver.Key);
                        toStop.Add(receiver);
                    }
                    else
                    {
                        entry.IdleSince = DateTime.UtcNow;
                        entry.Timer?.Dispose();
                        entry.Timer = new Timer(OnKeepAliveExpired, entry, TimeSpan.FromSeconds(keepAliveSeconds), Timeout.InfiniteTimeSpan);

                        foreach (var idle in _entries.Values
                            .Where(e => e.Users == 0)
                            .OrderByDescending(e => e.IdleSince)
                            .Skip(maxWarm)
                            .ToList())
                        {
                            idle.Timer?.Dispose();
                            _entries.Remove(idle.Receiver.Key);
                            toStop.Add(idle.Receiver);
                        }
                    }
                }
            }
        }

        foreach (var r in toStop)
        {
            StopReceiver(r);
        }
    }

    /// <summary>
    /// Gets the status of all receivers.
    /// </summary>
    /// <returns>The status list.</returns>
    public IReadOnlyList<ReceiverStatus> GetStatus()
    {
        lock (_lock)
        {
            return _entries.Values.Select(e =>
            {
                var r = e.Receiver;
                var stats = r.Processor.Stats;
                var layout = r.Processor.Layout;
                return new ReceiverStatus
                {
                    Name = r.Name,
                    Address = r.Key,
                    Users = e.Users,
                    Warm = e.Users == 0,
                    BitrateKbit = r.CurrentBitrate / 1000,
                    ContinuityErrors = Interlocked.Read(ref stats.ContinuityErrors),
                    TransportErrors = Interlocked.Read(ref stats.TransportErrors),
                    ReaderSkips = r.ReaderSkips,
                    Rejoins = r.Rejoins,
                    Gaps = Interlocked.Read(ref stats.Gaps),
                    BridgedSeconds = Math.Round(Interlocked.Read(ref stats.BridgedMs) / 1000.0, 1),
                    StartLatencyMs = r.StartLatencyMs,
                    UptimeSeconds = (long)(DateTime.UtcNow - r.CreatedUtc).TotalSeconds,
                    Video = r.Processor.Fingerprint?.ToString() ?? layout?.VideoCodec ?? string.Empty,
                    AudioTracks = layout?.Audio.Count ?? 0,
                    SocketBufferKib = r.EffectiveSocketBuffer / 1024,
                };
            }).ToList();
        }
    }

    /// <summary>
    /// Stops all receivers.
    /// </summary>
    public void StopAll()
    {
        List<MulticastReceiver> all;
        lock (_lock)
        {
            all = _entries.Values.Select(e => e.Receiver).ToList();
            foreach (var e in _entries.Values)
            {
                e.Timer?.Dispose();
            }

            _entries.Clear();
        }

        foreach (var r in all)
        {
            StopReceiver(r);
        }
    }

    /// <inheritdoc />
    public void Dispose() => StopAll();

    private static IPEndPoint ParseEndpoint(string address)
    {
        int colon = address.LastIndexOf(':');
        if (colon <= 0 || !IPAddress.TryParse(address.AsSpan(0, colon), out var ip) || !int.TryParse(address.AsSpan(colon + 1), out int port))
        {
            throw new FormatException("Invalid stream address: " + address);
        }

        return new IPEndPoint(ip, port);
    }

    private void OnKeepAliveExpired(object? state)
    {
        var entry = (Entry)state!;
        lock (_lock)
        {
            if (entry.Users > 0 || !_entries.TryGetValue(entry.Receiver.Key, out var current) || !ReferenceEquals(current, entry))
            {
                return;
            }

            entry.Timer?.Dispose();
            entry.Timer = null;
            _entries.Remove(entry.Receiver.Key);
        }

        StopReceiver(entry.Receiver);
    }

    private void StopReceiver(MulticastReceiver receiver)
    {
        try
        {
            ReceiverStopping?.Invoke(this, receiver);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Init7 TV7: error in stop handler");
        }

        receiver.Stop();
        _logger.LogInformation("Init7 TV7: left {Address} ({Name})", receiver.Key, receiver.Name);
    }

    private sealed class Entry
    {
        public Entry(MulticastReceiver receiver) => Receiver = receiver;

        public MulticastReceiver Receiver { get; }

        public int Users { get; set; }

        public Timer? Timer { get; set; }

        public DateTime IdleSince { get; set; }
    }
}
