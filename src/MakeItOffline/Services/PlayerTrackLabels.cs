using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Language hints read once, off the UI thread, when opening a file.</summary>
internal sealed record PlayerTrackLabels(string? MainLanguage, string[] DubLanguages)
{
    private sealed record DownloadInfo([property: JsonPropertyName("language")] string? Language);

    internal static PlayerTrackLabels Read(string videoPath, IReadOnlyList<string> dubs, IReadOnlyList<string>? separate = null)
    {
        var languages = dubs.Select(path => Path.GetExtension(Path.GetFileNameWithoutExtension(path)).TrimStart('.')).ToArray();
        string? main = null;
        try
        {
            // Next to the video, or in its .data sub-folder (Settings → Downloads → Saved with each video)
            var infoPath = CompanionFilePlacer.FindInfoJson(videoPath)
                ?? separate?.FirstOrDefault(f => CompanionFilePlacer.KindOf(f) == CompanionFilePlacer.Kind.InfoJson && File.Exists(f))
                ?? Path.ChangeExtension(videoPath, ".info.json");
            var info = new FileInfo(infoPath);
            if (info.Exists && info.Length > 0)
            {
                // Multi-language downloads can have very large format lists. Read only the
                // root language from the stream, skipping nested format and caption data.
                using var stream = info.OpenRead();
                main = Language(JsonSerializer.Deserialize<DownloadInfo>(stream)?.Language);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // An absent or damaged sidecar never prevents playback.
        }
        return new(main, languages);
    }

    internal static string? Language(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag) || tag is "und" or "mul" || tag.Length > 24)
            return null;
        try
        {
            var parts = tag.Split('-');
            if (parts[0].Length is < 2 or > 3 || !parts[0].All(char.IsAsciiLetter))
                return null;
            var language = CultureInfo.GetCultureInfo(parts[0]).EnglishName;
            if (language.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase))
                return null;
            if (parts.Length > 1 && parts[1].Length == 4)
                return CultureInfo.GetCultureInfo(tag).EnglishName;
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

    internal string[] Audio(string?[] embedded)
    {
        var labels = embedded.Select((name, i) => Label(name, i, "Track")).ToArray();
        if (labels.Length == 1)
            labels[0] = (MainLanguage ?? labels[0]) + (DubLanguages.Length > 0 ? " · Main" : "");
        return Distinguish([.. labels, .. DubLanguages.Select(tag => $"{Language(tag) ?? tag} · Dub")]);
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
