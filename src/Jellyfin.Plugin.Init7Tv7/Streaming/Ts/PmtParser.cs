using System;
using System.Collections.Generic;
using System.Text;

namespace Jellyfin.Plugin.Init7Tv7.Streaming.Ts;

/// <summary>
/// Kind of an elementary stream as far as the plugin is concerned.
/// </summary>
public enum EsKind
{
    /// <summary>Stream the plugin does not forward (data, SCTE-35, DSM-CC, HbbTV, ...).</summary>
    Other,

    /// <summary>Video.</summary>
    Video,

    /// <summary>Audio.</summary>
    Audio,

    /// <summary>DVB subtitles or teletext.</summary>
    Subtitle,
}

/// <summary>
/// What an audio track is meant for, from the DVB/ISO descriptors.
/// </summary>
public enum AudioPurpose
{
    /// <summary>Regular programme sound.</summary>
    Main,

    /// <summary>Clean audio / hearing impaired.</summary>
    CleanAudio,

    /// <summary>Audio description for the visually impaired.</summary>
    AudioDescription,

    /// <summary>Spoken subtitles.</summary>
    SpokenSubtitles,

    /// <summary>Music and effects only.</summary>
    MusicAndEffects,
}

/// <summary>
/// One elementary stream entry of a PMT.
/// </summary>
public sealed class ElementaryStreamInfo
{
    /// <summary>Gets or sets the stream_type.</summary>
    public byte StreamType { get; set; }

    /// <summary>Gets or sets the PID.</summary>
    public int Pid { get; set; }

    /// <summary>Gets or sets the raw ES_info descriptors.</summary>
    public byte[] Descriptors { get; set; } = Array.Empty<byte>();

    /// <summary>Gets or sets the kind.</summary>
    public EsKind Kind { get; set; }

    /// <summary>Gets or sets a short codec name (h264, hevc, mpeg2video, mp2, ac3, eac3, aac, dts, dvb_teletext, dvb_subtitle).</summary>
    public string Codec { get; set; } = string.Empty;

    /// <summary>Gets or sets the ISO 639-2 language code, or empty.</summary>
    public string Language { get; set; } = string.Empty;

    /// <summary>Gets or sets the audio purpose.</summary>
    public AudioPurpose Purpose { get; set; }

    /// <summary>Gets or sets the channel count announced by an AC-3/E-AC-3 descriptor (2 = stereo, 6 = 5.1), or 0.</summary>
    public int AnnouncedChannels { get; set; }

    /// <summary>Gets a stable text describing the stream for cache signatures.</summary>
    /// <returns>The signature part.</returns>
    public string Signature()
        => FormattableString.Invariant($"{Kind}:{StreamType:x2}:{Pid}:{Codec}:{Language}:{Purpose}:{AnnouncedChannels}");
}

/// <summary>
/// A parsed program map table.
/// </summary>
public sealed class PmtInfo
{
    /// <summary>Gets or sets the program number.</summary>
    public int ProgramNumber { get; set; }

    /// <summary>Gets or sets the version number.</summary>
    public int Version { get; set; }

    /// <summary>Gets or sets the PCR PID.</summary>
    public int PcrPid { get; set; }

    /// <summary>Gets or sets the program_info descriptors.</summary>
    public byte[] ProgramDescriptors { get; set; } = Array.Empty<byte>();

    /// <summary>Gets the elementary streams in PMT order.</summary>
    public List<ElementaryStreamInfo> Streams { get; } = new();
}

/// <summary>
/// Parses PAT and PMT sections.
/// </summary>
public static class PmtParser
{
    /// <summary>
    /// Reads the first program (program_number != 0) from a PAT section.
    /// </summary>
    /// <param name="section">The PAT section including CRC.</param>
    /// <param name="transportStreamId">The transport_stream_id.</param>
    /// <param name="programNumber">The program number.</param>
    /// <param name="pmtPid">The PMT PID.</param>
    /// <returns><c>true</c> if a program was found.</returns>
    public static bool TryParsePat(ReadOnlySpan<byte> section, out int transportStreamId, out int programNumber, out int pmtPid)
    {
        transportStreamId = 0;
        programNumber = 0;
        pmtPid = -1;
        if (section.Length < 12 || section[0] != 0x00)
        {
            return false;
        }

        transportStreamId = (section[3] << 8) | section[4];
        int end = section.Length - 4;
        for (int q = 8; q + 4 <= end; q += 4)
        {
            int number = (section[q] << 8) | section[q + 1];
            if (number == 0)
            {
                continue; // network PID
            }

            programNumber = number;
            pmtPid = ((section[q + 2] & 0x1F) << 8) | section[q + 3];
            return true;
        }

        return false;
    }

    /// <summary>
    /// Parses a PMT section.
    /// </summary>
    /// <param name="section">The PMT section including CRC.</param>
    /// <returns>The parsed PMT, or null if malformed.</returns>
    public static PmtInfo? ParsePmt(ReadOnlySpan<byte> section)
    {
        if (section.Length < 16 || section[0] != 0x02)
        {
            return null;
        }

        var pmt = new PmtInfo
        {
            ProgramNumber = (section[3] << 8) | section[4],
            Version = (section[5] >> 1) & 0x1F,
            PcrPid = ((section[8] & 0x1F) << 8) | section[9],
        };

        int programInfoLength = ((section[10] & 0x0F) << 8) | section[11];
        int end = section.Length - 4;
        int q = 12 + programInfoLength;
        if (q > end)
        {
            return null;
        }

        pmt.ProgramDescriptors = section.Slice(12, programInfoLength).ToArray();

        while (q + 5 <= end)
        {
            byte type = section[q];
            int pid = ((section[q + 1] & 0x1F) << 8) | section[q + 2];
            int infoLength = ((section[q + 3] & 0x0F) << 8) | section[q + 4];
            int esEnd = q + 5 + infoLength;
            if (esEnd > end)
            {
                break;
            }

            var es = new ElementaryStreamInfo
            {
                StreamType = type,
                Pid = pid,
                Descriptors = section.Slice(q + 5, infoLength).ToArray(),
            };
            Classify(es);
            pmt.Streams.Add(es);
            q = esEnd;
        }

        return pmt;
    }

    /// <summary>
    /// Fills kind, codec, language and purpose of an elementary stream from its stream_type and descriptors.
    /// </summary>
    /// <param name="es">The stream.</param>
    public static void Classify(ElementaryStreamInfo es)
    {
        switch (es.StreamType)
        {
            case 0x01:
            case 0x02:
                es.Kind = EsKind.Video;
                es.Codec = "mpeg2video";
                break;
            case 0x10:
                es.Kind = EsKind.Video;
                es.Codec = "mpeg4";
                break;
            case 0x1B:
                es.Kind = EsKind.Video;
                es.Codec = "h264";
                break;
            case 0x24:
                es.Kind = EsKind.Video;
                es.Codec = "hevc";
                break;
            case 0x03:
            case 0x04:
                es.Kind = EsKind.Audio;
                es.Codec = "mp2";
                break;
            case 0x0F:
            case 0x11:
                es.Kind = EsKind.Audio;
                es.Codec = "aac";
                break;
            case 0x81:
                es.Kind = EsKind.Audio;
                es.Codec = "ac3";
                break;
            case 0x87:
                es.Kind = EsKind.Audio;
                es.Codec = "eac3";
                break;
            default:
                es.Kind = EsKind.Other;
                break;
        }

        int languageAudioType = 0;
        int ac3Service = -1;
        int editorial = -1;
        string supplementaryLanguage = string.Empty;

        var d = es.Descriptors;
        int i = 0;
        while (i + 2 <= d.Length)
        {
            byte tag = d[i];
            int len = d[i + 1];
            if (i + 2 + len > d.Length)
            {
                break;
            }

            var body = new ReadOnlySpan<byte>(d, i + 2, len);
            switch (tag)
            {
                case 0x0A: // ISO_639_language_descriptor
                    if (len >= 4)
                    {
                        if (es.Language.Length == 0)
                        {
                            es.Language = ReadLanguage(body);
                        }

                        languageAudioType = body[3];
                    }

                    break;
                case 0x56: // teletext
                    if (es.StreamType == 0x06)
                    {
                        es.Kind = EsKind.Subtitle;
                        es.Codec = "dvb_teletext";
                        if (es.Language.Length == 0 && len >= 3)
                        {
                            es.Language = ReadLanguage(body);
                        }
                    }

                    break;
                case 0x59: // subtitling
                    if (es.StreamType == 0x06)
                    {
                        es.Kind = EsKind.Subtitle;
                        es.Codec = "dvb_subtitle";
                        if (es.Language.Length == 0 && len >= 3)
                        {
                            es.Language = ReadLanguage(body);
                        }
                    }

                    break;
                case 0x6A: // AC-3
                case 0x7A: // enhanced AC-3
                    if (es.StreamType == 0x06 || es.Kind == EsKind.Audio)
                    {
                        es.Kind = EsKind.Audio;
                        es.Codec = tag == 0x6A ? "ac3" : "eac3";
                        if (len >= 2 && (body[0] & 0x80) != 0)
                        {
                            int componentType = body[1];
                            ac3Service = (componentType >> 3) & 0x07;
                            es.AnnouncedChannels = (componentType & 0x07) switch
                            {
                                0 => 1,
                                1 => 2,
                                2 => 2,
                                3 => 2,
                                4 => 6,
                                5 => 8,
                                _ => 0,
                            };
                        }
                    }

                    break;
                case 0x7B: // DTS
                    if (es.StreamType == 0x06)
                    {
                        es.Kind = EsKind.Audio;
                        es.Codec = "dts";
                    }

                    break;
                case 0x7C: // AAC
                    if (es.StreamType == 0x06)
                    {
                        es.Kind = EsKind.Audio;
                        es.Codec = "aac";
                    }

                    break;
                case 0x7F: // extension descriptor
                    if (len >= 2 && body[0] == 0x06)
                    {
                        // supplementary_audio_descriptor
                        editorial = (body[1] >> 2) & 0x1F;
                        if ((body[1] & 0x01) != 0 && len >= 5)
                        {
                            supplementaryLanguage = ReadLanguage(body.Slice(2));
                        }
                    }

                    break;
            }

            i += 2 + len;
        }

        if (es.Kind != EsKind.Audio)
        {
            return;
        }

        if (supplementaryLanguage.Length > 0)
        {
            es.Language = supplementaryLanguage;
        }

        es.Purpose = AudioPurpose.Main;
        if (editorial >= 0)
        {
            es.Purpose = editorial switch
            {
                1 => AudioPurpose.AudioDescription,
                2 => AudioPurpose.CleanAudio,
                3 => AudioPurpose.SpokenSubtitles,
                _ => AudioPurpose.Main,
            };
        }

        if (es.Purpose == AudioPurpose.Main)
        {
            if (languageAudioType == 2)
            {
                es.Purpose = AudioPurpose.CleanAudio;
            }
            else if (languageAudioType == 3)
            {
                es.Purpose = AudioPurpose.AudioDescription;
            }
            else if (ac3Service == 1)
            {
                es.Purpose = AudioPurpose.MusicAndEffects;
            }
            else if (ac3Service == 2)
            {
                es.Purpose = AudioPurpose.AudioDescription;
            }
            else if (ac3Service == 3)
            {
                es.Purpose = AudioPurpose.CleanAudio;
            }
        }
    }

    private static string ReadLanguage(ReadOnlySpan<byte> body)
    {
        if (body.Length < 3)
        {
            return string.Empty;
        }

        var text = Encoding.ASCII.GetString(body.Slice(0, 3)).Trim().ToLowerInvariant();
        foreach (var c in text)
        {
            if (c < 'a' || c > 'z')
            {
                return string.Empty;
            }
        }

        return text;
    }
}
