using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.Init7Tv7.Configuration;

/// <summary>
/// Plugin settings. Defaults aim for: as close to live as possible, fast start, no stutter, no A/V drift.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    // ---- Setup ----

    /// <summary>Gets or sets a value indicating whether the tuner and guide entries are added to Live TV automatically.</summary>
    public bool AutoSetup { get; set; } = true;

    /// <summary>Gets or sets the plugin version that ran last; a new version reloads the guide once.</summary>
    public string? LastStartedVersion { get; set; }

    /// <summary>Gets or sets a value indicating whether Jellyfin restarts by itself after a plugin update as soon as nothing plays, records or runs.</summary>
    public bool RestartWhenIdleAfterUpdate { get; set; } = true;

    /// <summary>Gets or sets the version an automatic restart was done for; prevents repeated restarts if it does not load.</summary>
    public string? AutoRestartForVersion { get; set; }

    // ---- Sources ----

    /// <summary>Gets or sets the Init7 TV API base URL (an API proxy can be entered here).</summary>
    public string ApiBaseUrl { get; set; } = "https://api.tv.init7.net/api/";

    /// <summary>Gets or sets the URL of the full multicast channel list.</summary>
    public string M3uUrl { get; set; } = "https://api.init7.net/tvchannels.m3u";

    /// <summary>Gets or sets the URL of the Full HD (HEVC) multicast list for the SRG channels.</summary>
    public string FhdM3uUrl { get; set; } = "https://www.init7.net/files/srg-fhd-mc.m3u";

    // ---- Channels ----

    /// <summary>Gets or sets how the Full HD versions are used: Replace, Separate or Off.</summary>
    public string FhdMode { get; set; } = "Replace";

    /// <summary>Gets or sets the order of language groups for channel numbers, comma separated (empty keeps Init7's order).</summary>
    public string LanguageOrder { get; set; } = "de,fr,it,en";

    /// <summary>Gets or sets a comma separated list of language groups to hide (e.g. "world").</summary>
    public string HiddenGroups { get; set; } = string.Empty;

    // ---- Reception ----

    /// <summary>Gets or sets the requested socket receive buffer in megabytes.</summary>
    public int SocketBufferMegabytes { get; set; } = 8;

    /// <summary>Gets or sets the in-memory buffer per channel in megabytes.</summary>
    public int RingBufferMegabytes { get; set; } = 64;

    /// <summary>Gets or sets how long a channel stays joined after the last viewer left, in seconds (0 = leave at once).</summary>
    public int KeepAliveSeconds { get; set; } = 30;

    /// <summary>Gets or sets how many channels without viewers stay joined at most.</summary>
    public int MaxWarmChannels { get; set; } = 1;

    /// <summary>Gets or sets after how many seconds without data the multicast group is joined again.</summary>
    public int RejoinAfterSeconds { get; set; } = 2;

    /// <summary>
    /// Gets or sets a value indicating whether reception gaps are bridged: the stream resumes at the next key frame
    /// with continuous timestamps, so the player waits briefly instead of getting stuck at a jump.
    /// </summary>
    public bool BridgeGaps { get; set; } = true;

    /// <summary>Gets or sets the local IPv4 address of the network interface to join on (empty = automatic).</summary>
    public string MulticastInterface { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether output starts at a key frame.</summary>
    public bool StartAtKeyframe { get; set; } = true;

    /// <summary>Gets or sets the maximum time to wait for the first key frame, in milliseconds.</summary>
    public int StartTimeoutMs { get; set; } = 4000;

    // ---- Audio and subtitles ----

    /// <summary>Gets or sets a value indicating whether clean audio and audio description tracks are listed last.</summary>
    public bool AccessibilityAudioLast { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether Dolby Digital 5.1 tracks are listed before stereo tracks.</summary>
    public bool PreferSurroundAudio { get; set; }

    /// <summary>Gets or sets a value indicating whether audio description tracks are removed.</summary>
    public bool RemoveAudioDescription { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether DVB subtitles and teletext are kept in the stream, for recordings.
    /// Jellyfin cannot show them during live playback, so they are never offered there.
    /// </summary>
    public bool KeepSubtitlesInRecordings { get; set; }

    // ---- Playback ----

    /// <summary>Gets or sets a value indicating whether clients may play the stream directly (lowest delay at home).</summary>
    public bool AllowDirectPlay { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether Jellyfin may remux into a single endless file (off: HLS is used).</summary>
    public bool AllowDirectStream { get; set; }

    /// <summary>Gets or sets a value indicating whether fMP4 HLS may be used (needed for HEVC to clients).</summary>
    public bool AllowFmp4 { get; set; } = true;

    /// <summary>Gets or sets ffmpeg's analyzeduration for playback, in milliseconds.</summary>
    public int AnalyzeDurationMs { get; set; } = 1000;

    /// <summary>Gets or sets how many seconds of the stream are used to read the media info.</summary>
    public double ProbeSeconds { get; set; } = 1.5;

    /// <summary>Gets or sets how long media info is reused, in hours (0 = always probe).</summary>
    public int ProbeCacheHours { get; set; } = 720;

    /// <summary>Gets or sets the bitrate Jellyfin assumes when it knows nothing else, in Mbit/s.</summary>
    public int FallbackBitrateMbit { get; set; } = 30;

    // ---- Guide ----

    /// <summary>Gets or sets how many days of programme guide are loaded.</summary>
    public int EpgDays { get; set; } = 4;

    /// <summary>Gets or sets a value indicating whether every non-movie programme can be recorded as a series.</summary>
    public bool AllProgramsAsSeries { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether cast, director and country are added to descriptions.</summary>
    public bool ExtendedDescriptions { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether the guide shows the pictures Init7 provides for programmes.</summary>
    public bool ProgramImages { get; set; } = true;

    /// <summary>Gets or sets an optional XMLTV source (URL or file path, plain or gzip) for programme pictures; Init7 itself provides none.</summary>
    public string PictureXmltvUrl { get; set; } = string.Empty;
}
