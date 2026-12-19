using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Jellyfin.Plugin.Init7Tv7.Streaming.Ts;

/// <summary>
/// Options for how the output PMT is built.
/// </summary>
public sealed class TsLayoutOptions
{
    /// <summary>Gets or sets a value indicating whether clean audio and audio description tracks go after the regular ones.</summary>
    public bool AccessibilityAudioLast { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether multichannel (5.1) regular tracks go before stereo ones.</summary>
    public bool PreferSurroundAudio { get; set; }

    /// <summary>Gets or sets a value indicating whether audio description tracks are removed entirely.</summary>
    public bool RemoveAudioDescription { get; set; }

    /// <summary>Gets or sets a value indicating whether DVB subtitles and teletext are kept.</summary>
    public bool KeepSubtitles { get; set; } = true;
}

/// <summary>
/// The elementary streams the plugin forwards and the PMT it writes for them. The layout is pinned for the
/// lifetime of a receiver, so stream indexes stay the same for every consumer of that receiver.
/// </summary>
public sealed class PmtLayout
{
    private PmtLayout(PmtInfo source, List<ElementaryStreamInfo> video, List<ElementaryStreamInfo> audio, List<ElementaryStreamInfo> subtitles)
    {
        Source = source;
        Video = video;
        Audio = audio;
        Subtitles = subtitles;
        Ordered = video.Concat(audio).Concat(subtitles).ToList();
        Signature = BuildSignature();
    }

    /// <summary>Gets the PMT the layout was made from.</summary>
    public PmtInfo Source { get; }

    /// <summary>Gets the video stream (zero or one entry).</summary>
    public IReadOnlyList<ElementaryStreamInfo> Video { get; }

    /// <summary>Gets the audio streams in output order.</summary>
    public IReadOnlyList<ElementaryStreamInfo> Audio { get; }

    /// <summary>Gets the subtitle streams in output order.</summary>
    public IReadOnlyList<ElementaryStreamInfo> Subtitles { get; }

    /// <summary>Gets all forwarded streams in output (= ffmpeg index) order.</summary>
    public IReadOnlyList<ElementaryStreamInfo> Ordered { get; }

    /// <summary>Gets the video PID or -1.</summary>
    public int VideoPid => Video.Count > 0 ? Video[0].Pid : -1;

    /// <summary>Gets the video codec or empty.</summary>
    public string VideoCodec => Video.Count > 0 ? Video[0].Codec : string.Empty;

    /// <summary>Gets a text identifying the layout, used as part of the media info cache key.</summary>
    public string Signature { get; }

    /// <summary>
    /// Selects and orders the streams of a PMT.
    /// </summary>
    /// <param name="pmt">The source PMT.</param>
    /// <param name="options">The layout options.</param>
    /// <returns>The layout.</returns>
    public static PmtLayout Create(PmtInfo pmt, TsLayoutOptions options)
    {
        var video = pmt.Streams.Where(s => s.Kind == EsKind.Video).Take(1).ToList();

        var audio = pmt.Streams
            .Where(s => s.Kind == EsKind.Audio)
            .Where(s => !(options.RemoveAudioDescription && s.Purpose == AudioPurpose.AudioDescription))
            .Select((s, i) => (Stream: s, Index: i))
            .OrderBy(t => options.AccessibilityAudioLast ? PurposeRank(t.Stream.Purpose) : 0)
            .ThenBy(t => options.PreferSurroundAudio && t.Stream.Purpose == AudioPurpose.Main && t.Stream.AnnouncedChannels > 2 ? 0 : 1)
            .ThenBy(t => t.Index)
            .Select(t => t.Stream)
            .ToList();

        var subtitles = options.KeepSubtitles
            ? pmt.Streams.Where(s => s.Kind == EsKind.Subtitle).ToList()
            : new List<ElementaryStreamInfo>();

        return new PmtLayout(pmt, video, audio, subtitles);
    }

    /// <summary>
    /// Whether the layout can stay for a newer PMT. Stream indexes must not change under running consumers, so
    /// the layout only changes when the video stream changed or none of the audio streams is left; an audio
    /// track that comes and goes keeps its place (without packets while it is gone).
    /// </summary>
    /// <param name="pmt">The newer PMT.</param>
    /// <returns><c>true</c> if the layout is still valid.</returns>
    public bool IsCompatibleWith(PmtInfo pmt)
    {
        bool Present(ElementaryStreamInfo s) => pmt.Streams.Any(n => n.Pid == s.Pid && n.StreamType == s.StreamType);

        if (Video.Count > 0 && !Present(Video[0]))
        {
            return false;
        }

        if (Video.Count == 0 && pmt.Streams.Any(s => s.Kind == EsKind.Video))
        {
            return false;
        }

        return Audio.Count == 0 || Audio.Any(Present);
    }

    /// <summary>
    /// Builds the output PMT section (with CRC) listing only the forwarded streams, in output order.
    /// </summary>
    /// <param name="version">The version number to write.</param>
    /// <returns>The section bytes.</returns>
    public byte[] BuildSection(int version)
    {
        var body = new List<byte>(256)
        {
            0x02, // table_id
            0, // section_length, filled below
            0,
            (byte)(Source.ProgramNumber >> 8),
            (byte)Source.ProgramNumber,
            (byte)(0xC1 | ((version & 0x1F) << 1)), // reserved, version, current_next=1
            0x00, // section_number
            0x00, // last_section_number
            (byte)(0xE0 | ((Source.PcrPid >> 8) & 0x1F)),
            (byte)Source.PcrPid,
            (byte)(0xF0 | ((Source.ProgramDescriptors.Length >> 8) & 0x0F)),
            (byte)Source.ProgramDescriptors.Length,
        };
        body.AddRange(Source.ProgramDescriptors);

        foreach (var s in Ordered)
        {
            body.Add(s.StreamType);
            body.Add((byte)(0xE0 | ((s.Pid >> 8) & 0x1F)));
            body.Add((byte)s.Pid);
            body.Add((byte)(0xF0 | ((s.Descriptors.Length >> 8) & 0x0F)));
            body.Add((byte)s.Descriptors.Length);
            body.AddRange(s.Descriptors);
        }

        int sectionLength = body.Count - 3 + 4; // after the length field, including CRC
        body[1] = (byte)(0xB0 | ((sectionLength >> 8) & 0x0F));
        body[2] = (byte)sectionLength;

        var bytes = body.ToArray();
        uint crc = Crc32Mpeg.Compute(bytes);
        var section = new byte[bytes.Length + 4];
        bytes.CopyTo(section, 0);
        section[^4] = (byte)(crc >> 24);
        section[^3] = (byte)(crc >> 16);
        section[^2] = (byte)(crc >> 8);
        section[^1] = (byte)crc;
        return section;
    }

    /// <summary>
    /// Builds a PAT section (with CRC) listing a single program.
    /// </summary>
    /// <param name="transportStreamId">The transport_stream_id.</param>
    /// <param name="programNumber">The program number.</param>
    /// <param name="pmtPid">The PMT PID.</param>
    /// <param name="version">The version number.</param>
    /// <returns>The section bytes.</returns>
    public static byte[] BuildPatSection(int transportStreamId, int programNumber, int pmtPid, int version)
    {
        var bytes = new byte[]
        {
            0x00,
            0xB0,
            13, // section_length: 5 header + 4 program + 4 CRC
            (byte)(transportStreamId >> 8),
            (byte)transportStreamId,
            (byte)(0xC1 | ((version & 0x1F) << 1)),
            0x00,
            0x00,
            (byte)(programNumber >> 8),
            (byte)programNumber,
            (byte)(0xE0 | ((pmtPid >> 8) & 0x1F)),
            (byte)pmtPid,
        };
        uint crc = Crc32Mpeg.Compute(bytes);
        var section = new byte[bytes.Length + 4];
        bytes.CopyTo(section, 0);
        section[^4] = (byte)(crc >> 24);
        section[^3] = (byte)(crc >> 16);
        section[^2] = (byte)(crc >> 8);
        section[^1] = (byte)crc;
        return section;
    }

    private static int PurposeRank(AudioPurpose purpose) => purpose switch
    {
        AudioPurpose.Main => 0,
        AudioPurpose.MusicAndEffects => 1,
        AudioPurpose.CleanAudio => 2,
        AudioPurpose.SpokenSubtitles => 3,
        AudioPurpose.AudioDescription => 4,
        _ => 5,
    };

    private string BuildSignature()
    {
        var sb = new StringBuilder();
        foreach (var s in Ordered)
        {
            sb.Append(s.Signature()).Append(';');
        }

        return sb.ToString();
    }
}
