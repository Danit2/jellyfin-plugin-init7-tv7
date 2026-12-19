using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Init7Tv7.Catalog;
using Jellyfin.Plugin.Init7Tv7.Streaming;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Init7Tv7.LiveTv;

/// <summary>
/// A live stream of one channel. It uses the shared receiver of the channel's multicast group; every consumer
/// (playback, recording, direct play) gets its own reader that starts at the newest key frame.
/// </summary>
public sealed class Init7LiveStream : ILiveStream, IDirectStreamProvider
{
    /// <summary>A player that has not read for this long counts as gone once Jellyfin has closed the stream.</summary>
    private const long MaxReaderIdleMs = 60_000;

    private static readonly TimeSpan IdleCheckInterval = TimeSpan.FromSeconds(15);

    private readonly Init7Channel _channel;
    private readonly ReceiverManager _receivers;
    private readonly MediaInfoService _mediaInfo;
    private readonly IServerApplicationHost _appHost;
    private readonly ILogger _logger;
    private readonly object _lock = new();
    private readonly ReaderTracker _readers = new();
    private MulticastReceiver? _receiver;
    private Timer? _idleTimer;
    private bool _closed;
    private bool _deferralLogged;

    /// <summary>
    /// Initializes a new instance of the <see cref="Init7LiveStream"/> class.
    /// </summary>
    /// <param name="channel">The channel.</param>
    /// <param name="mediaSource">The media source (filled in on open).</param>
    /// <param name="tunerHostId">The tuner host ID.</param>
    /// <param name="receivers">The receiver manager.</param>
    /// <param name="mediaInfo">The media info service.</param>
    /// <param name="appHost">The server application host.</param>
    /// <param name="logger">The logger.</param>
    public Init7LiveStream(
        Init7Channel channel,
        MediaSourceInfo mediaSource,
        string tunerHostId,
        ReceiverManager receivers,
        MediaInfoService mediaInfo,
        IServerApplicationHost appHost,
        ILogger logger)
    {
        _channel = channel;
        MediaSource = mediaSource;
        TunerHostId = tunerHostId;
        OriginalStreamId = mediaSource.Id;
        _receivers = receivers;
        _mediaInfo = mediaInfo;
        _appHost = appHost;
        _logger = logger;
        UniqueId = Guid.NewGuid().ToString("N");
    }

    /// <inheritdoc />
    public int ConsumerCount { get; set; } = 1;

    /// <inheritdoc />
    public string OriginalStreamId { get; set; }

    /// <inheritdoc />
    public string TunerHostId { get; }

    /// <inheritdoc />
    public bool EnableStreamSharing => true;

    /// <inheritdoc />
    public MediaSourceInfo MediaSource { get; set; }

    /// <inheritdoc />
    public string UniqueId { get; }

    /// <inheritdoc />
    public async Task Open(CancellationToken openCancellationToken)
    {
        var config = Plugin.Instance?.Configuration ?? new Configuration.PluginConfiguration();
        var started = DateTime.UtcNow;
        var receiver = _receivers.Acquire(_channel.StreamAddress, _channel.Name, TunerSettings.CreateReceiverOptions(config));
        bool warm = receiver.Processor.HasStarted;
        lock (_lock)
        {
            _receiver = receiver;
        }

        try
        {
            // Joining a group Init7 has just stopped sending to can take up to ~12 s, so wait generously.
            var timeout = TimeSpan.FromMilliseconds(Math.Clamp(config.StartTimeoutMs, 1000, 20000) + 12000);
            if (!await receiver.WaitUntilStartedAsync(timeout, openCancellationToken).ConfigureAwait(false))
            {
                var reason = receiver.Datagrams == 0
                    ? "no multicast data arrived (check IGMP / that Jellyfin runs in host network mode)"
                    : "the stream did not become playable in time";
                throw new IOException(string.Format(
                    System.Globalization.CultureInfo.InvariantCulture,
                    "Init7 TV7: {0} ({1}): {2}",
                    _channel.Name,
                    _channel.StreamAddress,
                    reason));
            }

            var info = await _mediaInfo.GetAsync(receiver, openCancellationToken).ConfigureAwait(false);

            MediaSource.Path = _appHost.GetApiUrlForLocalAccess() + "/LiveTv/LiveStreamFiles/" + UniqueId + "/stream.ts";
            MediaSource.Protocol = MediaProtocol.Http;
            MediaSource.Container = "ts";
            if (info is not null)
            {
                MediaSource.MediaStreams = info.Streams;
                if (info.Bitrate is > 0)
                {
                    MediaSource.Bitrate = info.Bitrate;
                }
            }
            else
            {
                // No reliable stream list: let Jellyfin probe the opened stream itself.
                MediaSource.MediaStreams = new List<MediaStream>();
                if (receiver.AverageBitrate > 0)
                {
                    MediaSource.Bitrate = (int)Math.Min(receiver.AverageBitrate, int.MaxValue);
                }
            }

            _logger.LogInformation(
                "Init7 TV7: {Name} ready after {Ms} ms ({Source}, {Users})",
                _channel.Name,
                (int)(DateTime.UtcNow - started).TotalMilliseconds,
                info is null ? "Jellyfin probes" : info.FromCache ? "media info cached" : "media info probed",
                warm ? "channel was still joined" : "first key frame after " + receiver.StartLatencyMs + " ms");
        }
        catch
        {
            await Close().ConfigureAwait(false);
            throw;
        }
    }

    /// <inheritdoc />
    public Stream GetStream()
    {
        MulticastReceiver? receiver;
        lock (_lock)
        {
            receiver = _closed ? null : _receiver;
        }

        if (receiver is null)
        {
            throw new ObjectDisposedException(nameof(Init7LiveStream));
        }

        var handle = _readers.Add(Environment.TickCount64);
        return new TrackedReader(receiver.CreateReader(), handle, OnReaderClosed);
    }

    /// <inheritdoc />
    public Task Close()
    {
        lock (_lock)
        {
            if (_closed)
            {
                return Task.CompletedTask;
            }
        }

        if (_readers.RequestClose())
        {
            Release();
            return Task.CompletedTask;
        }

        // Jellyfin's consumer count can be too low (a phone that lost its web socket is counted out twice),
        // so it may close a stream another device still plays. Keep the channel while players still read.
        // Usually the last reader closes a moment later anyway; the timer only reports and cleans up.
        lock (_lock)
        {
            if (_idleTimer is null && !_closed)
            {
                _idleTimer = new Timer(_ => CheckIdleReaders(), null, IdleCheckInterval, IdleCheckInterval);
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Close().GetAwaiter().GetResult();
    }

    private void OnReaderClosed(ReaderTracker.Handle handle)
    {
        if (_readers.Remove(handle))
        {
            if (Volatile.Read(ref _deferralLogged))
            {
                _logger.LogInformation("Init7 TV7: the last player of {Name} stopped, channel released", _channel.Name);
            }

            Release();
        }
    }

    private void CheckIdleReaders()
    {
        int readers = _readers.Count;
        if (readers > 0 && !Volatile.Read(ref _deferralLogged))
        {
            Volatile.Write(ref _deferralLogged, true);
            _logger.LogInformation(
                "Init7 TV7: Jellyfin closed {Name}, but {Readers} player(s) still read it; the channel stays joined until they stop",
                _channel.Name,
                readers);
        }

        if (_readers.ReleaseIdle(Environment.TickCount64, MaxReaderIdleMs, out int dropped))
        {
            _logger.LogInformation(
                "Init7 TV7: {Readers} player(s) of {Name} stopped reading, channel released",
                dropped,
                _channel.Name);
            Release();
        }
    }

    private void Release()
    {
        MulticastReceiver? receiver;
        lock (_lock)
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            receiver = _receiver;
            _idleTimer?.Dispose();
            _idleTimer = null;
        }

        if (receiver is not null)
        {
            var config = Plugin.Instance?.Configuration ?? new Configuration.PluginConfiguration();
            _receivers.Release(receiver, config.KeepAliveSeconds, config.MaxWarmChannels);
        }
    }

    /// <summary>
    /// A reader handed to Jellyfin (direct play, ffmpeg or a recording) that reports reads and its end.
    /// </summary>
    private sealed class TrackedReader : Stream
    {
        private readonly Stream _inner;
        private readonly ReaderTracker.Handle _handle;
        private readonly Action<ReaderTracker.Handle> _onClosed;
        private int _disposed;

        public TrackedReader(Stream inner, ReaderTracker.Handle handle, Action<ReaderTracker.Handle> onClosed)
        {
            _inner = inner;
            _handle = handle;
            _onClosed = onClosed;
        }

        public override bool CanRead => _inner.CanRead;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            _handle.Touch(Environment.TickCount64);
            return _inner.Read(buffer, offset, count);
        }

        public override int Read(Span<byte> buffer)
        {
            _handle.Touch(Environment.TickCount64);
            return _inner.Read(buffer);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _handle.Touch(Environment.TickCount64);
            return _inner.ReadAsync(buffer, cancellationToken);
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _inner.Dispose();
                _onClosed(_handle);
            }

            base.Dispose(disposing);
        }
    }
}
