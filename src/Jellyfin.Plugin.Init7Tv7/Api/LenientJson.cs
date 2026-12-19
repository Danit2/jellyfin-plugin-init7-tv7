using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.Init7Tv7.Api;

/// <summary>
/// Forgiving JSON converters for the undocumented Init7 API. A field with an unexpected type
/// becomes empty instead of dropping the whole channel or programme.
/// </summary>
public static class LenientJson
{
    /// <summary>
    /// Creates serializer options with all forgiving converters.
    /// </summary>
    /// <returns>The options.</returns>
    public static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            NumberHandling = JsonNumberHandling.AllowReadingFromString,
        };
        options.Converters.Add(new StringConverter());
        options.Converters.Add(new NullableBoolConverter());
        options.Converters.Add(new BoolConverter());
        options.Converters.Add(new NullableIntConverter());
        options.Converters.Add(new StringListConverter());
        options.Converters.Add(new CreditListConverter());
        return options;
    }

    /// <summary>
    /// Reads any scalar as text: strings as they are, numbers and booleans in their JSON form.
    /// </summary>
    /// <param name="element">The element.</param>
    /// <returns>The text or null.</returns>
    public static string? AsText(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => element.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null,
    };

    private static string? ReadText(ref Utf8JsonReader reader)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String:
                return reader.GetString();
            case JsonTokenType.Number:
                using (var doc = JsonDocument.ParseValue(ref reader))
                {
                    return doc.RootElement.GetRawText();
                }

            case JsonTokenType.True:
                return "true";
            case JsonTokenType.False:
                return "false";
            case JsonTokenType.StartObject:
            case JsonTokenType.StartArray:
                reader.Skip();
                return null;
            default:
                return null;
        }
    }

    private static bool? ReadBool(ref Utf8JsonReader reader)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.True:
                return true;
            case JsonTokenType.False:
                return false;
            case JsonTokenType.Number:
                return reader.TryGetInt64(out long n) ? n != 0 : null;
            case JsonTokenType.String:
                var s = reader.GetString();
                if (bool.TryParse(s, out bool b))
                {
                    return b;
                }

                return s switch
                {
                    "1" or "yes" => true,
                    "0" or "no" => false,
                    _ => null,
                };
            case JsonTokenType.StartObject:
            case JsonTokenType.StartArray:
                reader.Skip();
                return null;
            default:
                return null;
        }
    }

    private sealed class StringConverter : JsonConverter<string?>
    {
        public override bool HandleNull => true;

        public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => ReadText(ref reader);

        public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options)
        {
            if (value is null)
            {
                writer.WriteNullValue();
            }
            else
            {
                writer.WriteStringValue(value);
            }
        }
    }

    private sealed class NullableBoolConverter : JsonConverter<bool?>
    {
        public override bool HandleNull => true;

        public override bool? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => ReadBool(ref reader);

        public override void Write(Utf8JsonWriter writer, bool? value, JsonSerializerOptions options)
        {
            if (value is null)
            {
                writer.WriteNullValue();
            }
            else
            {
                writer.WriteBooleanValue(value.Value);
            }
        }
    }

    private sealed class BoolConverter : JsonConverter<bool>
    {
        public override bool Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => ReadBool(ref reader) ?? false;

        public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options) => writer.WriteBooleanValue(value);
    }

    private sealed class NullableIntConverter : JsonConverter<int?>
    {
        public override bool HandleNull => true;

        public override int? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.Number:
                    if (reader.TryGetInt32(out int i))
                    {
                        return i;
                    }

                    return reader.TryGetDouble(out double d) && d is >= int.MinValue and <= int.MaxValue ? (int)d : null;
                case JsonTokenType.String:
                    return int.TryParse(reader.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int p) ? p : null;
                case JsonTokenType.StartObject:
                case JsonTokenType.StartArray:
                    reader.Skip();
                    return null;
                default:
                    return null;
            }
        }

        public override void Write(Utf8JsonWriter writer, int? value, JsonSerializerOptions options)
        {
            if (value is null)
            {
                writer.WriteNullValue();
            }
            else
            {
                writer.WriteNumberValue(value.Value);
            }
        }
    }

    /// <summary>
    /// A list of texts. Also takes a single text, and objects with a <c>name</c> or <c>title</c>.
    /// </summary>
    private sealed class StringListConverter : JsonConverter<List<string>?>
    {
        public override bool HandleNull => true;

        public override List<string>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            switch (root.ValueKind)
            {
                case JsonValueKind.Array:
                    var list = new List<string>();
                    foreach (var element in root.EnumerateArray())
                    {
                        var text = element.ValueKind == JsonValueKind.Object ? NameOf(element) : AsText(element);
                        if (!string.IsNullOrWhiteSpace(text))
                        {
                            list.Add(text);
                        }
                    }

                    return list;
                case JsonValueKind.String:
                    var single = root.GetString();
                    return string.IsNullOrWhiteSpace(single) ? new List<string>() : new List<string> { single };
                default:
                    return null;
            }
        }

        public override void Write(Utf8JsonWriter writer, List<string>? value, JsonSerializerOptions options)
        {
            if (value is null)
            {
                writer.WriteNullValue();
                return;
            }

            writer.WriteStartArray();
            foreach (var s in value)
            {
                writer.WriteStringValue(s);
            }

            writer.WriteEndArray();
        }

        private static string? NameOf(JsonElement element)
        {
            foreach (var name in new[] { "name", "title", "value", "src", "url" })
            {
                if (element.TryGetProperty(name, out var p))
                {
                    var text = AsText(p);
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        return text;
                    }
                }
            }

            return null;
        }
    }

    /// <summary>
    /// Credits; entries that are not objects are skipped.
    /// </summary>
    private sealed class CreditListConverter : JsonConverter<List<ApiCredit>?>
    {
        public override bool HandleNull => true;

        public override List<ApiCredit>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var list = new List<ApiCredit>();
            foreach (var element in root.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                string? position = null;
                string? name = null;
                foreach (var p in element.EnumerateObject())
                {
                    if (p.NameEquals("position") || p.NameEquals("role") || p.NameEquals("type"))
                    {
                        position ??= AsText(p.Value);
                    }
                    else if (p.NameEquals("name"))
                    {
                        name = AsText(p.Value);
                    }
                }

                if (!string.IsNullOrWhiteSpace(name))
                {
                    list.Add(new ApiCredit { Position = position, Name = name });
                }
            }

            return list;
        }

        public override void Write(Utf8JsonWriter writer, List<ApiCredit>? value, JsonSerializerOptions options)
        {
            if (value is null)
            {
                writer.WriteNullValue();
                return;
            }

            writer.WriteStartArray();
            foreach (var c in value)
            {
                writer.WriteStartObject();
                writer.WriteString("position", c.Position);
                writer.WriteString("name", c.Name);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }
    }
}
