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
    private readonly Init7Channel _channel;
    private readonly ReceiverManager _receivers;
    private readonly MediaInfoService _mediaInfo;
    private readonly IServerApplicationHost _appHost;
    private readonly ILogger _logger;
    private readonly object _lock = new();
    private MulticastReceiver? _receiver;
    private bool _closed;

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
            receiver = _receiver;
        }

        if (receiver is null)
        {
            throw new ObjectDisposedException(nameof(Init7LiveStream));
        }

        return receiver.CreateReader();
    }

    /// <inheritdoc />
    public Task Close()
    {
        MulticastReceiver? receiver;
        lock (_lock)
        {
            if (_closed)
            {
                return Task.CompletedTask;
            }

            _closed = true;
            receiver = _receiver;
        }

        if (receiver is not null)
        {
            var config = Plugin.Instance?.Configuration ?? new Configuration.PluginConfiguration();
            _receivers.Release(receiver, config.KeepAliveSeconds, config.MaxWarmChannels);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Close().GetAwaiter().GetResult();
    }
}
