using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.Init7Tv7.Api;

/// <summary>
/// Django REST paged response.
/// </summary>
/// <typeparam name="T">The item type.</typeparam>
public sealed class PagedResponse<T>
{
    /// <summary>Gets or sets the total number of items.</summary>
    [JsonPropertyName("count")]
    public int Count { get; set; }

    /// <summary>Gets or sets the items of this page.</summary>
    [JsonPropertyName("results")]
    public List<T> Results { get; set; } = new();
}

/// <summary>
/// Answer of <c>v4/allowed/</c>.
/// </summary>
public sealed class AllowedResponse
{
    /// <summary>Gets or sets the client IP Init7 sees.</summary>
    [JsonPropertyName("ip")]
    public string? Ip { get; set; }

    /// <summary>Gets or sets a value indicating whether TV7 is allowed for this connection.</summary>
    [JsonPropertyName("allowed")]
    public bool Allowed { get; set; }
}

/// <summary>
/// A channel of <c>tvchannel/</c>.
/// </summary>
public sealed class ApiChannel
{
    /// <summary>Gets or sets the primary key (a UUID; numbers are read as text too).</summary>
    [JsonPropertyName("pk")]
    public string? Pk { get; set; }

    /// <summary>Gets or sets the name.</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>Gets or sets the canonical name.</summary>
    [JsonPropertyName("canonical_name")]
    public string? CanonicalName { get; set; }

    /// <summary>Gets or sets a value indicating whether the channel is HD.</summary>
    [JsonPropertyName("hd")]
    public bool? Hd { get; set; }

    /// <summary>Gets or sets the multicast URL.</summary>
    [JsonPropertyName("src")]
    public string? Src { get; set; }

    /// <summary>Gets or sets the logo URL.</summary>
    [JsonPropertyName("logo")]
    public string? Logo { get; set; }

    /// <summary>Gets or sets a value indicating whether the channel is visible.</summary>
    [JsonPropertyName("visible")]
    public bool? Visible { get; set; }

    /// <summary>Gets or sets the order.</summary>
    [JsonPropertyName("ordernum")]
    public int? OrderNum { get; set; }

    /// <summary>Gets or sets the order within the language.</summary>
    [JsonPropertyName("langordernum")]
    public int? LangOrderNum { get; set; }

    /// <summary>Gets or sets the language group.</summary>
    [JsonPropertyName("language")]
    public string? Language { get; set; }
}

/// <summary>
/// Time range of a programme.
/// </summary>
public sealed class ApiTimeslot
{
    /// <summary>Gets or sets the start (ISO 8601).</summary>
    [JsonPropertyName("lower")]
    public string? Lower { get; set; }

    /// <summary>Gets or sets the end (ISO 8601).</summary>
    [JsonPropertyName("upper")]
    public string? Upper { get; set; }
}

/// <summary>
/// A credit of a programme.
/// </summary>
public sealed class ApiCredit
{
    /// <summary>Gets or sets the role (actor, director, host, ...).</summary>
    [JsonPropertyName("position")]
    public string? Position { get; set; }

    /// <summary>Gets or sets the name.</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }
}

/// <summary>
/// A programme of <c>epg/</c>.
/// </summary>
public sealed class ApiEpgItem
{
    /// <summary>Gets or sets the primary key (a UUID; numbers are read as text too).</summary>
    [JsonPropertyName("pk")]
    public string? Pk { get; set; }

    /// <summary>Gets or sets the time slot.</summary>
    [JsonPropertyName("timeslot")]
    public ApiTimeslot? Timeslot { get; set; }

    /// <summary>Gets or sets the title.</summary>
    [JsonPropertyName("title")]
    public string? Title { get; set; }

    /// <summary>Gets or sets the episode title.</summary>
    [JsonPropertyName("sub_title")]
    public string? SubTitle { get; set; }

    /// <summary>Gets or sets the description.</summary>
    [JsonPropertyName("desc")]
    public string? Desc { get; set; }

    /// <summary>Gets or sets the categories (English names).</summary>
    [JsonPropertyName("categories")]
    public List<string>? Categories { get; set; }

    /// <summary>Gets or sets the production country (free text).</summary>
    [JsonPropertyName("country")]
    public string? Country { get; set; }

    /// <summary>Gets or sets the episode number (xmltv_ns).</summary>
    [JsonPropertyName("episode_num")]
    public string? EpisodeNum { get; set; }

    /// <summary>Gets or sets the rating (string or number).</summary>
    [JsonPropertyName("rating")]
    public JsonElement? Rating { get; set; }

    /// <summary>Gets or sets the rating system ("age").</summary>
    [JsonPropertyName("rating_system")]
    public string? RatingSystem { get; set; }

    /// <summary>Gets or sets the credits.</summary>
    [JsonPropertyName("credits")]
    public List<ApiCredit>? Credits { get; set; }

    /// <summary>Gets or sets the picture URLs of the programme.</summary>
    [JsonPropertyName("icons")]
    public List<string>? Icons { get; set; }

    /// <summary>Gets or sets the date / production year (rarely filled).</summary>
    [JsonPropertyName("date")]
    public JsonElement? Date { get; set; }

    /// <summary>Gets or sets the channel (an object with <c>src</c>; tolerated if it is something else).</summary>
    [JsonPropertyName("channel")]
    public JsonElement? Channel { get; set; }

    /// <summary>
    /// Gets the multicast URL of the programme's channel.
    /// </summary>
    /// <returns>The URL or null.</returns>
    public string? GetChannelSrc()
    {
        if (Channel is { ValueKind: JsonValueKind.Object } channel
            && channel.TryGetProperty("src", out var src)
            && src.ValueKind == JsonValueKind.String)
        {
            return src.GetString();
        }

        return null;
    }
}
