using System;
using System.Collections.Generic;
using System.Net;
using Jellyfin.Plugin.Init7Tv7.Catalog;
using Jellyfin.Plugin.Init7Tv7.Configuration;
using Jellyfin.Plugin.Init7Tv7.Streaming;
using Jellyfin.Plugin.Init7Tv7.Streaming.Ts;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;

namespace Jellyfin.Plugin.Init7Tv7.LiveTv;

/// <summary>
/// Turns plugin settings into receiver options and media sources.
/// </summary>
public static class TunerSettings
{
    /// <summary>
    /// Creates receiver options from the settings.
    /// </summary>
    /// <param name="config">The settings.</param>
    /// <returns>The options.</returns>
    public static ReceiverOptions CreateReceiverOptions(PluginConfiguration config)
    {
        IPAddress? localInterface = null;
        if (!string.IsNullOrWhiteSpace(config.MulticastInterface) && IPAddress.TryParse(config.MulticastInterface.Trim(), out var parsed))
        {
            localInterface = parsed;
        }

        return new ReceiverOptions
        {
            SocketBufferBytes = Math.Clamp(config.SocketBufferMegabytes, 1, 64) * 1024 * 1024,
            RingBufferBytes = Math.Clamp(config.RingBufferMegabytes, 16, 512) * 1024 * 1024,
            RejoinAfterMs = Math.Clamp(config.RejoinAfterSeconds, 2, 60) * 1000,
            InterfaceAddress = localInterface,
            Processor = new TsProcessorOptions
            {
                StartAtKeyframe = config.StartAtKeyframe,
                StartTimeoutMs = Math.Clamp(config.StartTimeoutMs, 500, 20000),
                InjectPsiAtKeyframes = true,
                BridgeGaps = config.BridgeGaps,
                Layout = new TsLayoutOptions
                {
                    AccessibilityAudioLast = config.AccessibilityAudioLast,
                    PreferSurroundAudio = config.PreferSurroundAudio,
                    RemoveAudioDescription = config.RemoveAudioDescription,
                    KeepSubtitles = config.KeepSubtitlesInRecordings,
                },
            },
        };
    }

    /// <summary>
    /// Creates the media source of a channel before it is opened.
    /// </summary>
    /// <param name="channel">The channel.</param>
    /// <param name="config">The settings.</param>
    /// <param name="mediaInfo">The media info service (for known streams and bitrate).</param>
    /// <returns>The media source.</returns>
    public static MediaSourceInfo CreateMediaSource(Init7Channel channel, PluginConfiguration config, MediaInfoService mediaInfo)
    {
        var known = mediaInfo.GetLatestStreams(channel.StreamAddress);
        int? bitrate = mediaInfo.GetKnownBitrate(channel.StreamAddress)
            ?? (channel.IsFhd ? 27_000_000 : 12_000_000);

        return new MediaSourceInfo
        {
            Id = "init7_" + channel.StreamAddress.Replace(':', '_').Replace('.', '_'),
            Name = channel.Name,
            Path = "udp://@" + channel.StreamAddress,
            Protocol = MediaProtocol.Udp,
            Container = "ts",
            IsRemote = false,
            IsInfiniteStream = true,
            RequiresOpening = true,
            RequiresClosing = true,
            RequiresLooping = false,
            SupportsProbing = true,
            SupportsTranscoding = true,
            SupportsDirectPlay = config.AllowDirectPlay,
            SupportsDirectStream = config.AllowDirectStream,
            ReadAtNativeFramerate = false,
            IgnoreDts = false,
            GenPtsInput = false,
            UseMostCompatibleTranscodingProfile = !config.AllowFmp4,
            AnalyzeDurationMs = Math.Clamp(config.AnalyzeDurationMs, 200, 10000),
            FallbackMaxStreamingBitrate = Math.Clamp(config.FallbackBitrateMbit, 1, 200) * 1_000_000,
            Bitrate = bitrate,
            MediaStreams = known ?? new List<MediaStream>(),
        };
    }
}
