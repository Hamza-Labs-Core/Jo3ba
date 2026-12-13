using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Language hints read once, off the UI thread, when opening a file.</summary>
internal sealed record PlayerTrackLabels(string? MainLanguage, string[] DubLanguages)
{
    internal static PlayerTrackLabels Read(string videoPath, IReadOnlyList<string> dubs)
    {
        var languages = dubs.Select(path => Path.GetExtension(Path.GetFileNameWithoutExtension(path)).TrimStart('.')).ToArray();
        string? main = null;
        try
        {
            var info = new FileInfo(Path.ChangeExtension(videoPath, ".info.json"));
            if (info.Exists && info.Length is > 0 and <= 8 * 1024 * 1024)
            {
                using var stream = info.OpenRead();
                using var metadata = JsonDocument.Parse(stream);
                var root = metadata.RootElement;
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("language", out var language) &&
                    language.ValueKind == JsonValueKind.String)
                    main = Language(language.GetString());
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // An absent or damaged sidecar never prevents playback.
        }
        return new(main, languages);
    }

    private static string? Language(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag) || tag is "und" or "mul" || tag.Length > 24)
            return null;
        try
        {
            var parts = tag.Split('-');
            var language = CultureInfo.GetCultureInfo(parts[0]).EnglishName;
            if (language.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase))
                return null;
            return parts.Length > 1 && parts[1].Length == 2
                ? $"{language} ({parts[1].ToUpperInvariant()})" : language;
        }
        catch (CultureNotFoundException)
        {
            return null;
        }
    }

    internal static string Label(string? name, int index, string fallback)
    {
        if (string.IsNullOrWhiteSpace(name))
            return $"{fallback} {index + 1}";
        // VLC supplies "Track 1 - [English]" even for files whose language tag is wrong.
        var start = name.IndexOf(" - [", StringComparison.Ordinal);
        if (start >= 6 && name.StartsWith("Track ", StringComparison.Ordinal) && name.EndsWith(']') &&
            int.TryParse(name.AsSpan(6, start - 6), out _) && name.Length > start + 5)
            return name[(start + 4)..^1];
        return name;
    }

    internal string[] Audio(string?[] names)
    {
        var labels = names.Select((name, i) => Label(name, i, "Track")).ToArray();
        // Only infer sources with one main track and one companion. With multiple embedded
        // streams or multiple dubs VLC's ordering alone cannot identify an external file.
        if (names.Length == 2 && DubLanguages.Length == 1)
        {
            labels[0] = $"{MainLanguage ?? labels[0]} · Main";
            labels[1] = $"{Language(DubLanguages[0]) ?? labels[1]} · Dub";
        }
        else if (names.Length == 1 && DubLanguages.Length == 0 && MainLanguage != null)
            labels[0] = MainLanguage;
        return Distinguish(labels);
    }

    internal static string[] Distinguish(string[] labels)
    {
        var duplicates = labels.GroupBy(name => name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < labels.Length; i++)
            if (duplicates.Contains(labels[i]))
                labels[i] = $"{labels[i]} · Track {i + 1}";
        return labels;
    }
}
