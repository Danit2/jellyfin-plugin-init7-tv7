using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Init7Tv7.Catalog;
using Jellyfin.Plugin.Init7Tv7.Configuration;
using Jellyfin.Plugin.Init7Tv7.Streaming;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.LiveTv;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Init7Tv7.LiveTv;

/// <summary>
/// Jellyfin tuner for Init7 TV7 multicast. Appears under Live TV &gt; Tuner Devices as "Init7 TV7".
/// </summary>
public sealed class Init7TunerHost : ITunerHost, IConfigurableTunerHost
{
    /// <summary>The tuner type.</summary>
    public const string TunerType = "init7tv7";

    private const string LiveTvConfigKey = "livetv";

    private readonly ChannelCatalog _catalog;
    private readonly ReceiverManager _receivers;
    private readonly MediaInfoService _mediaInfo;
    private readonly IServerApplicationHost _appHost;
    private readonly IConfigurationManager _config;
    private readonly ILogger<Init7TunerHost> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="Init7TunerHost"/> class.
    /// </summary>
    /// <param name="catalog">The channel catalog.</param>
    /// <param name="receivers">The receiver manager.</param>
    /// <param name="mediaInfo">The media info service.</param>
    /// <param name="appHost">The application host.</param>
    /// <param name="config">The configuration manager.</param>
    /// <param name="logger">The logger.</param>
    public Init7TunerHost(
        ChannelCatalog catalog,
        ReceiverManager receivers,
        MediaInfoService mediaInfo,
        IServerApplicationHost appHost,
        IConfigurationManager config,
        ILogger<Init7TunerHost> logger)
    {
        _catalog = catalog;
        _receivers = receivers;
        _mediaInfo = mediaInfo;
        _appHost = appHost;
        _config = config;
        _logger = logger;
        _receivers.ReceiverStopping += (_, receiver) => _mediaInfo.RememberBitrate(receiver.Key, receiver.AverageBitrate);
    }

    /// <inheritdoc />
    public string Name => "Init7 TV7";

    /// <inheritdoc />
    public string Type => TunerType;

    /// <inheritdoc />
    public bool IsSupported => true;

    private static PluginConfiguration Settings => Plugin.Instance?.Configuration ?? new PluginConfiguration();

    /// <inheritdoc />
    public async Task<List<ChannelInfo>> GetChannels(bool enableCache, CancellationToken cancellationToken)
    {
        var tuner = GetTunerInfo();
        if (tuner is null)
        {
            return new List<ChannelInfo>();
        }

        var channels = await _catalog.GetChannelsAsync(!enableCache, cancellationToken).ConfigureAwait(false);
        return channels.Select(c => ToChannelInfo(c, tuner.Id)).ToList();
    }

    /// <inheritdoc />
    public async Task<List<MediaSourceInfo>> GetChannelStreamMediaSources(string channelId, CancellationToken cancellationToken)
    {
        if (!IsOurs(channelId))
        {
            return new List<MediaSourceInfo>();
        }

        var channel = await _catalog.FindAsync(channelId, cancellationToken).ConfigureAwait(false);
        if (channel is null)
        {
            return new List<MediaSourceInfo>();
        }

        return new List<MediaSourceInfo> { TunerSettings.CreateMediaSource(channel, Settings, _mediaInfo) };
    }

    /// <inheritdoc />
    public async Task<ILiveStream> GetChannelStream(string channelId, string streamId, IList<ILiveStream> currentLiveStreams, CancellationToken cancellationToken)
    {
        if (!IsOurs(channelId))
        {
            throw new FileNotFoundException();
        }

        var channel = await _catalog.FindAsync(channelId, cancellationToken).ConfigureAwait(false)
            ?? throw new FileNotFoundException("Init7 TV7 channel not found: " + channelId);

        var tunerId = GetTunerInfo()?.Id ?? TunerType;
        var mediaSource = TunerSettings.CreateMediaSource(channel, Settings, _mediaInfo);
        var liveStream = new Init7LiveStream(channel, mediaSource, tunerId, _receivers, _mediaInfo, _appHost, _logger);
        await liveStream.Open(cancellationToken).ConfigureAwait(false);
        return liveStream;
    }

    /// <inheritdoc />
    public Task<List<TunerHostInfo>> DiscoverDevices(int discoveryDurationMs, CancellationToken cancellationToken)
        => Task.FromResult(new List<TunerHostInfo>());

    /// <inheritdoc />
    public Task Validate(TunerHostInfo info) => Task.CompletedTask;

    /// <summary>
    /// Converts a channel.
    /// </summary>
    /// <param name="channel">The channel.</param>
    /// <param name="tunerHostId">The tuner host ID.</param>
    /// <returns>The channel info.</returns>
    public static ChannelInfo ToChannelInfo(Init7Channel channel, string tunerHostId)
    {
        return new ChannelInfo
        {
            Id = channel.Id,
            TunerChannelId = channel.Id,
            Name = channel.Name,
            Number = channel.Number,
            ImageUrl = channel.Logo,
            HasImage = !string.IsNullOrEmpty(channel.Logo),
            ChannelType = channel.IsRadio ? MediaBrowser.Model.LiveTv.ChannelType.Radio : MediaBrowser.Model.LiveTv.ChannelType.TV,
            TunerHostId = tunerHostId,
            ChannelGroup = GroupName(channel.Group),
            IsHD = channel.IsHd,
            VideoCodec = channel.IsFhd ? "hevc" : null,
            Path = "udp://@" + channel.StreamAddress,
        };
    }

    private static string? GroupName(string group) => group switch
    {
        "de" => "Deutsch",
        "fr" => "Français",
        "it" => "Italiano",
        "en" => "English",
        "" => null,
        _ => group,
    };

    private static bool IsOurs(string? channelId)
        => !string.IsNullOrEmpty(channelId) && channelId.StartsWith(Init7Channel.IdPrefix, StringComparison.OrdinalIgnoreCase);

    private TunerHostInfo? GetTunerInfo()
    {
        var options = _config.GetConfiguration<LiveTvOptions>(LiveTvConfigKey);
        return options.TunerHosts?.FirstOrDefault(t => string.Equals(t.Type, TunerType, StringComparison.OrdinalIgnoreCase));
    }
}
