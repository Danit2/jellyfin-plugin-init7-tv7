namespace Jellyfin.Plugin.Init7Tv7.Catalog;

/// <summary>
/// One channel of the lineup.
/// </summary>
public sealed class Init7Channel
{
    /// <summary>The prefix of all channel IDs of this plugin.</summary>
    public const string IdPrefix = "init7_";

    /// <summary>Gets or sets the Jellyfin channel ID (prefix plus key).</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Gets or sets the key: the regular multicast address ("233.50.230.80:5000"), shared by M3U, API and EPG.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>Gets or sets the address the stream is received from (differs from <see cref="Key"/> for Full HD).</summary>
    public string StreamAddress { get; set; } = string.Empty;

    /// <summary>Gets or sets the channel number.</summary>
    public string Number { get; set; } = string.Empty;

    /// <summary>Gets or sets the name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the logo URL.</summary>
    public string? Logo { get; set; }

    /// <summary>Gets or sets the language group (de, fr, it, en, ...).</summary>
    public string Group { get; set; } = string.Empty;

    /// <summary>Gets or sets the tvg-name used to match Full HD versions.</summary>
    public string TvgName { get; set; } = string.Empty;

    /// <summary>Gets or sets Init7's canonical channel name (for example "srf1"), used by XMLTV files as channel ID.</summary>
    public string CanonicalName { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the stream is the Full HD (HEVC) version.</summary>
    public bool IsFhd { get; set; }

    /// <summary>Gets or sets a value indicating whether the channel is HD.</summary>
    public bool IsHd { get; set; }

    /// <summary>Gets or sets a value indicating whether it is a radio station.</summary>
    public bool IsRadio { get; set; }

    /// <summary>
    /// Builds the channel ID for a key.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="suffix">Optional suffix.</param>
    /// <returns>The ID.</returns>
    public static string BuildId(string key, string? suffix = null)
        => IdPrefix + key.Replace(':', '_') + (suffix ?? string.Empty);
}
