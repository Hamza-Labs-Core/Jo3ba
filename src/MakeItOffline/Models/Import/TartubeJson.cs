using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MakeItOffline.Avalonia.Models.Import;

/// <summary>
/// How a Tartube export is read: a value of another type than expected is converted or left out, and an item that
/// cannot be read is skipped and named, so one odd value never stops the import.
/// </summary>
internal static partial class TartubeJson
{
    /// <param name="skipped">Gets what names each item that could not be read.</param>
    public static JsonSerializerOptions Options(ICollection<string> skipped) => new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        MaxDepth = 512,
        Converters =
        {
            new Tolerant<string>(Text), new Tolerant<bool?>(Flag), new Tolerant<double?>(Number), new Tolerant<long?>(Whole),
            new Tolerant<int?>(r => (int?)InRange(Whole(r), int.MinValue, int.MaxValue)),
            new Tolerant<int>(r => (int)(InRange(Whole(r), int.MinValue, int.MaxValue) ?? 0)),
            new MediaObjects(skipped)
        }
    };

    /// <summary>The text of a string or number; null for anything else.</summary>
    public static string? Text(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => Valid(value.GetString, () => value.GetRawText()),
        JsonValueKind.Number => value.GetRawText(),
        _ => null
    };

    private static string? Text(Utf8JsonReader reader)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String or JsonTokenType.PropertyName:
                try
                {
                    return reader.GetString();
                }
                catch (InvalidOperationException)
                {
                    return WithoutHalfSigns($"\"{Encoding.UTF8.GetString(reader.ValueSpan)}\"");
                }
            case JsonTokenType.Number:
                return Encoding.UTF8.GetString(reader.ValueSpan);
            default:
                return null;
        }
    }

    private static string? Valid(Func<string?> read, Func<string> raw)
    {
        try
        {
            return read();
        }
        catch (InvalidOperationException)
        {
            return WithoutHalfSigns(raw());
        }
    }

    /// <summary>Tartube's own export writes half a sign (an emoji cut in two) as "\ud83d", which is no valid text.</summary>
    private static string? WithoutHalfSigns(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<string>(HalfSign().Replace(json, m => m.Groups["whole"].Success ? m.Value : "\\ufffd"));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"(?<whole>\\[^u]|\\ud[89ab][0-9a-f]{2}\\ud[c-f][0-9a-f]{2})|\\ud[89a-f][0-9a-f]{2}", RegexOptions.IgnoreCase)]
    private static partial Regex HalfSign();

    private static bool? Flag(Utf8JsonReader reader) => reader.TokenType switch
    {
        JsonTokenType.True => true,
        JsonTokenType.False => false,
        JsonTokenType.String when bool.TryParse(Text(reader), out var flag) => flag,
        _ => Number(reader) is { } number ? number != 0 : null
    };

    private static double? Number(Utf8JsonReader reader) => reader.TokenType is JsonTokenType.Number or JsonTokenType.String &&
        double.TryParse(Text(reader), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : null;

    private static long? Whole(Utf8JsonReader reader) =>
        reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out var whole) ? whole
        : Number(reader) is { } number and > -9e18 and < 9e18 ? (long)number : null;

    private static long? InRange(long? number, long least, long most) => number >= least && number <= most ? number : null;

    private delegate T? ReadValue<T>(Utf8JsonReader reader);

    private sealed class Tolerant<T>(ReadValue<T> read) : JsonConverter<T>
    {
        // A null too, for the numbers that cannot be null
        public override bool HandleNull => true;

        public override T? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var value = read(reader);
            // Passes over a list or an object
            reader.Skip();
            return value;
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => throw new NotSupportedException();
    }

    private sealed class MediaObjects(ICollection<string> skipped) : JsonConverter<Dictionary<string, TartubeMediaObject>>
    {
        private int _lastOwnId;

        public override Dictionary<string, TartubeMediaObject> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var items = new Dictionary<string, TartubeMediaObject>();
            if (reader.TokenType != JsonTokenType.StartObject)
            {
                reader.Skip();
                return items;
            }

            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                var key = Text(reader) ?? string.Empty;
                reader.Read();
                var start = reader;
                try
                {
                    if (reader.TokenType == JsonTokenType.StartObject &&
                        JsonSerializer.Deserialize<TartubeMediaObject>(ref reader, options) is { } item)
                    {
                        item.Type ??= string.Empty;
                        item.Name ??= string.Empty;
                        // Its number is also its place in the database; one that is no number gets one no other has
                        if (item.DbId == 0)
                            item.DbId = int.TryParse(key, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var id) && id != 0 ? id : --_lastOwnId;
                        items[key] = item;
                        continue;
                    }
                }
                catch (JsonException)
                {
                    // Named below
                }

                reader = start;
                reader.Skip();
                skipped.Add($"#{key}");
            }

            return items;
        }

        public override void Write(Utf8JsonWriter writer, Dictionary<string, TartubeMediaObject> value, JsonSerializerOptions options) =>
            throw new NotSupportedException();
    }
}
