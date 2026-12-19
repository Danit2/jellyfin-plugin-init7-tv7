using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Init7Tv7.Streaming.Ts;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Init7Tv7.Streaming;

/// <summary>
/// Options of a multicast receiver.
/// </summary>
public sealed class ReceiverOptions
{
    /// <summary>Gets or sets the requested socket receive buffer in bytes.</summary>
    public int SocketBufferBytes { get; set; } = 8 * 1024 * 1024;

    /// <summary>Gets or sets the ring buffer size in bytes.</summary>
    public int RingBufferBytes { get; set; } = 64 * 1024 * 1024;

    /// <summary>Gets or sets after how many milliseconds without data the group is joined again.</summary>
    public int RejoinAfterMs { get; set; } = 2000;

    /// <summary>Gets or sets the local interface address, or null for automatic.</summary>
    public IPAddress? InterfaceAddress { get; set; }

    /// <summary>Gets or sets the TS processor options.</summary>
    public TsProcessorOptions Processor { get; set; } = new();
}

/// <summary>
/// Joins one multicast group (or listens on a unicast UDP port), runs the packets through the
/// <see cref="TsStreamProcessor"/> and keeps the result in a <see cref="TsRingBuffer"/>.
/// Reception runs on its own thread and never waits for consumers.
/// </summary>
public sealed class MulticastReceiver : IDisposable
{
    private const int IpProtoIp = 0;
    private const int IpMulticastAll = 49; // Linux

    // A silence this long is never normal: even radio channels send a datagram every ~50 ms.
    private const int SilenceNoticeMs = 500;

    // Leaving and joining again restarts the network's wait for the group, so further attempts are spaced out.
    private const int RejoinRetryMs = 15000;

    private readonly ReceiverOptions _options;
    private readonly ILogger _logger;
    private readonly TaskCompletionSource<bool> _startedSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Socket? _socket;
    private Thread? _thread;
    private volatile bool _stopping;
    private long _bytesReceived;
    private long _datagrams;
    private long _readerSkips;
    private int _rejoins;
    private long _currentBitrate;
    private long _firstOutputAtMs = -1;
    private long _joinedAtMs;
    private long _startLatencyMs = -1;
    private long _lastDataAtMs;
    private long _lastGapMs;

    /// <summary>
    /// Initializes a new instance of the <see cref="MulticastReceiver"/> class.
    /// </summary>
    /// <param name="key">The receiver key (stream address).</param>
    /// <param name="name">Display name.</param>
    /// <param name="endpoint">Multicast group (or unicast address) and port.</param>
    /// <param name="options">The options.</param>
    /// <param name="logger">The logger.</param>
    public MulticastReceiver(string key, string name, IPEndPoint endpoint, ReceiverOptions options, ILogger logger)
    {
        Key = key;
        Name = name;
        Endpoint = endpoint;
        _options = options;
        _logger = logger;
        Buffer = new TsRingBuffer(options.RingBufferBytes);
        Processor = new TsStreamProcessor(Buffer, options.Processor);
        Processor.Started += (_, _) =>
        {
            _startLatencyMs = Environment.TickCount64 - _joinedAtMs;
            _firstOutputAtMs = Environment.TickCount64;
            _startedSignal.TrySetResult(true);
        };
        Processor.LayoutChanged += (_, _) =>
            _logger.LogWarning("Init7 TV7: stream layout of {Name} ({Endpoint}) changed; new viewers get the new layout", Name, Endpoint);
    }

    /// <summary>Gets the receiver key.</summary>
    public string Key { get; }

    /// <summary>Gets the display name.</summary>
    public string Name { get; }

    /// <summary>Gets the endpoint.</summary>
    public IPEndPoint Endpoint { get; }

    /// <summary>Gets the buffer.</summary>
    public TsRingBuffer Buffer { get; }

    /// <summary>Gets the TS processor.</summary>
    public TsStreamProcessor Processor { get; }

    /// <summary>Gets the effective socket receive buffer in bytes.</summary>
    public int EffectiveSocketBuffer { get; private set; }

    /// <summary>Gets a value indicating whether the receiving thread has stopped.</summary>
    public bool IsStopped { get; private set; }

    /// <summary>Gets bytes received from the network.</summary>
    public long BytesReceived => Interlocked.Read(ref _bytesReceived);

    /// <summary>Gets datagrams received.</summary>
    public long Datagrams => Interlocked.Read(ref _datagrams);

    /// <summary>Gets how often a reader had to skip forward.</summary>
    public long ReaderSkips => Interlocked.Read(ref _readerSkips);

    /// <summary>Gets how often the group was joined again.</summary>
    public int Rejoins => Volatile.Read(ref _rejoins);

    /// <summary>Gets the length of the last silence in milliseconds.</summary>
    public long LastGapMs => Interlocked.Read(ref _lastGapMs);

    /// <summary>Gets the output bitrate over the last second in bit/s.</summary>
    public long CurrentBitrate => Interlocked.Read(ref _currentBitrate);

    /// <summary>Gets the time from joining to the first key frame in milliseconds, or -1.</summary>
    public long StartLatencyMs => Interlocked.Read(ref _startLatencyMs);

    /// <summary>Gets the time the receiver was created.</summary>
    public DateTime CreatedUtc { get; } = DateTime.UtcNow;

    /// <summary>
    /// Gets the average output bitrate since the first key frame in bit/s, or 0 if less than one second.
    /// </summary>
    public long AverageBitrate
    {
        get
        {
            long first = Interlocked.Read(ref _firstOutputAtMs);
            if (first < 0)
            {
                return 0;
            }

            long elapsed = Environment.TickCount64 - first;
            return elapsed < 1000 ? 0 : Buffer.Position * 8 * 1000 / elapsed;
        }
    }

    /// <summary>Gets the milliseconds since the output started, or -1.</summary>
    public long OutputAgeMs
    {
        get
        {
            long first = Interlocked.Read(ref _firstOutputAtMs);
            return first < 0 ? -1 : Environment.TickCount64 - first;
        }
    }

    /// <summary>
    /// Opens the socket, joins the group and starts receiving.
    /// </summary>
    public void Start()
    {
        _joinedAtMs = Environment.TickCount64;
        _lastDataAtMs = _joinedAtMs;
        _socket = OpenSocket();
        _thread = new Thread(ReceiveLoop)
        {
            IsBackground = true,
            Name = "Init7 " + Key,
        };
        try
        {
            _thread.Priority = ThreadPriority.AboveNormal;
        }
        catch (Exception ex) when (ex is ThreadStateException or PlatformNotSupportedException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Init7 TV7: thread priority not changed");
        }

        _thread.Start();
    }

    /// <summary>
    /// Waits until the output has started (PAT, PMT and a key frame).
    /// </summary>
    /// <param name="timeout">The timeout.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><c>true</c> if started.</returns>
    public async Task<bool> WaitUntilStartedAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        try
        {
            return await _startedSignal.Task.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    /// <summary>
    /// Waits until the output covers at least <paramref name="duration"/> from its start.
    /// </summary>
    /// <param name="duration">The duration.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task WaitForOutputAsync(TimeSpan duration, CancellationToken cancellationToken)
    {
        while (!IsStopped)
        {
            long age = OutputAgeMs;
            if (age >= duration.TotalMilliseconds)
            {
                return;
            }

            int wait = age < 0 ? 50 : (int)Math.Clamp(duration.TotalMilliseconds - age, 10, 250);
            await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Creates a reader that starts at the newest key frame.
    /// </summary>
    /// <returns>The stream.</returns>
    public Stream CreateReader() => Buffer.CreateReader(() => Interlocked.Increment(ref _readerSkips));

    /// <summary>
    /// Stops receiving and leaves the group.
    /// </summary>
    public void Stop()
    {
        if (_stopping)
        {
            return;
        }

        _stopping = true;
        try
        {
            _socket?.Close();
        }
        catch (SocketException)
        {
        }

        if (_thread is not null && _thread != Thread.CurrentThread)
        {
            _thread.Join(TimeSpan.FromSeconds(3));
        }

        Buffer.Complete();
        IsStopped = true;
        _startedSignal.TrySetResult(false);
    }

    /// <inheritdoc />
    public void Dispose() => Stop();

    private static bool IsMulticast(IPAddress address)
    {
        var b = address.GetAddressBytes();
        return address.AddressFamily == AddressFamily.InterNetwork && b[0] >= 224 && b[0] <= 239;
    }

    private Socket OpenSocket()
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            try
            {
                socket.ReceiveBufferSize = _options.SocketBufferBytes;
            }
            catch (SocketException ex)
            {
                _logger.LogDebug(ex, "Init7 TV7: could not set the receive buffer");
            }

            socket.ReceiveTimeout = 1000;
            bool multicast = IsMulticast(Endpoint.Address);

            if (multicast && OperatingSystem.IsLinux())
            {
                // Only deliver datagrams of the groups this socket joined itself, not of every group the host joined.
                try
                {
                    socket.SetRawSocketOption(IpProtoIp, IpMulticastAll, BitConverter.GetBytes(0));
                }
                catch (SocketException ex)
                {
                    _logger.LogDebug(ex, "Init7 TV7: IP_MULTICAST_ALL not supported");
                }
            }

            bool bound = false;
            if (multicast && (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD()))
            {
                // Binding to the group address filters out other groups on the same port.
                try
                {
                    socket.Bind(new IPEndPoint(Endpoint.Address, Endpoint.Port));
                    bound = true;
                }
                catch (SocketException ex)
                {
                    _logger.LogDebug(ex, "Init7 TV7: binding to the group address failed, using any address");
                }
            }

            if (!bound)
            {
                socket.Bind(new IPEndPoint(multicast ? IPAddress.Any : Endpoint.Address, Endpoint.Port));
            }

            if (multicast)
            {
                Join(socket);
            }

            EffectiveSocketBuffer = socket.ReceiveBufferSize;
            if (EffectiveSocketBuffer < _options.SocketBufferBytes / 2)
            {
                _logger.LogWarning(
                    "Init7 TV7: receive buffer is only {Effective} bytes instead of {Requested}. Raise net.core.rmem_max on the host (e.g. 16777216) for fewer packet losses.",
                    EffectiveSocketBuffer,
                    _options.SocketBufferBytes);
            }

            _logger.LogInformation(
                "Init7 TV7: joined {Endpoint} for {Name} (receive buffer {Buffer} bytes)",
                Endpoint,
                Name,
                EffectiveSocketBuffer);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private void Join(Socket socket)
    {
        var option = new MulticastOption(Endpoint.Address, _options.InterfaceAddress ?? IPAddress.Any);
        socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, option);
    }

    private void Rejoin(long silenceMs)
    {
        var socket = _socket;
        if (socket is null || !IsMulticast(Endpoint.Address))
        {
            return;
        }

        try
        {
            var option = new MulticastOption(Endpoint.Address, _options.InterfaceAddress ?? IPAddress.Any);
            try
            {
                socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.DropMembership, option);
            }
            catch (SocketException)
            {
            }

            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, option);
            Interlocked.Increment(ref _rejoins);
            _logger.LogWarning("Init7 TV7: no data from {Endpoint} ({Name}) for {Silence} ms, joined the group again", Endpoint, Name, silenceMs);
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            _logger.LogWarning(ex, "Init7 TV7: rejoining {Endpoint} failed", Endpoint);
        }
    }

    private void ReceiveLoop()
    {
        var datagram = new byte[65536];
        long windowStart = Environment.TickCount64;
        long windowPosition = 0;
        long lastRejoin = -1;
        bool hadData = false;
        try
        {
            while (!_stopping)
            {
                int n = 0;
                try
                {
                    n = _socket!.Receive(datagram);
                }
                catch (SocketException ex) when (ex.SocketErrorCode is SocketError.TimedOut or SocketError.WouldBlock)
                {
                }
                catch (SocketException ex) when (!_stopping)
                {
                    _logger.LogWarning(ex, "Init7 TV7: receive error on {Endpoint}", Endpoint);
                    Thread.Sleep(100);
                }
                catch (Exception ex) when (ex is ObjectDisposedException or SocketException)
                {
                    break;
                }

                long now = Environment.TickCount64;
                if (n > 0)
                {
                    long silence = now - _lastDataAtMs;
                    if (hadData && silence >= SilenceNoticeMs)
                    {
                        Processor.NotifySilence();
                        Interlocked.Exchange(ref _lastGapMs, silence);
                        if (silence >= 1000)
                        {
                            _logger.LogInformation("Init7 TV7: data from {Endpoint} ({Name}) back after {Silence} ms", Endpoint, Name, silence);
                        }
                    }

                    hadData = true;
                    lastRejoin = -1;
                    _lastDataAtMs = now;
                    Interlocked.Increment(ref _datagrams);
                    Interlocked.Add(ref _bytesReceived, n);
                    Processor.Process(datagram.AsSpan(0, n));
                }
                else if (hadData
                    && now - _lastDataAtMs > _options.RejoinAfterMs
                    && (lastRejoin < 0 || now - lastRejoin > RejoinRetryMs))
                {
                    // Only a group that delivered before is joined again; a slow first join is left alone,
                    // since leaving would restart the network's wait.
                    lastRejoin = now;
                    Rejoin(now - _lastDataAtMs);
                }

                if (now - windowStart >= 1000)
                {
                    long position = Buffer.Position;
                    Interlocked.Exchange(ref _currentBitrate, (position - windowPosition) * 8 * 1000 / (now - windowStart));
                    windowPosition = position;
                    windowStart = now;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Init7 TV7: receiver for {Endpoint} stopped with an error", Endpoint);
        }
        finally
        {
            IsStopped = true;
            Buffer.Complete();
            _startedSignal.TrySetResult(false);
        }
    }
}
