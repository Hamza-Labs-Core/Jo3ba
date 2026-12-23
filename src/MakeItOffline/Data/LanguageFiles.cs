using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace MakeItOffline.Avalonia.Data;

/// <summary>
/// The dubbed audio tracks and subtitles saved as files of their own next to a video, in every language:
/// "Talk.es.m4a", "Talk.en-US.webm" (dubs) and "Talk.ar.vtt", "Talk.srt" (subtitles). They are part of the video:
/// they move, are renamed and are deleted with it, and its details list them.
/// </summary>
internal static class LanguageFiles
{
    /// <summary>The kinds of audio file a dubbed track is saved as.</summary>
    internal static readonly string[] AudioExtensions = [".m4a", ".webm", ".opus", ".ogg", ".mp3", ".aac", ".mka", ".flac", ".wav"];

    /// <summary>The kinds of subtitle file.</summary>
    internal static readonly string[] SubtitleExtensions =
        [".srt", ".vtt", ".ass", ".ssa", ".sub", ".lrc", ".ttml", ".srv1", ".srv2", ".srv3", ".json3"];

    // "ar", "en-US", "zh-Hans", "ar-orig"; anything else is part of a title or a download piece like f251
    private static readonly Regex LanguageTag =
        new(@"^[a-z]{2,3}(-[A-Za-z0-9]{1,8}){0,2}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>Whether a name ending (without the dot) is a language code.</summary>
    internal static bool IsLanguageTag(string text) => LanguageTag.IsMatch(text);

    // A per-type subtitle template adds "cc-<label>" before yt-dlp's language tag.
    internal static string SubtitleTag(string middle)
    {
        if (!middle.StartsWith(Services.FileTypeNames.SubtitleMarker, StringComparison.OrdinalIgnoreCase))
            return middle;
        var dot = middle.LastIndexOf('.');
        return dot > 0 ? middle[(dot + 1)..] : middle;
    }

    /// <summary>
    /// The language of a dubbed audio file by its name ("Talk.es.m4a" is "es"); null for any other file, including
    /// download pieces ("Talk.f251.webm") and unfinished files ("Talk.temp.webm").
    /// </summary>
    internal static string? DubLanguageOf(string file)
    {
        if (!AudioExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
            return null;
        var stem = Path.GetFileNameWithoutExtension(file);
        var tag = Path.GetExtension(stem).TrimStart('.');
        return tag.Length > 0 && stem.Length > tag.Length + 1 && IsLanguageTag(tag) ? tag : null;
    }

    /// <summary>Whether a file is named like a dubbed audio track of some video ("Talk.es.m4a").</summary>
    internal static bool IsDubName(string file) => DubLanguageOf(file) != null;

    /// <summary>
    /// The names of the videos among <paramref name="files"/> (all in one folder): a dubbed audio track of another of
    /// them ("Talk.es.m4a" beside "Talk.mp4") is part of that video, not a video of its own.
    /// </summary>
    internal static HashSet<string> VideoNames(IEnumerable<string> files)
    {
        var list = files.ToList();
        var names = list.Select(Path.GetFileNameWithoutExtension).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in list)
        {
            if (IsDubName(file) && Path.GetFileNameWithoutExtension(file) is { } stem &&
                names.Contains(Path.GetFileNameWithoutExtension(stem)))
            {
                names.Remove(stem);
            }
        }

        return names;
    }

    /// <summary>
    /// <paramref name="files"/> without the dubbed audio tracks of the other videos in the same folder, so a dub is
    /// never taken for a video.
    /// </summary>
    internal static List<string> WithoutDubs(IEnumerable<string> files)
    {
        var result = new List<string>();
        foreach (var folder in files.GroupBy(f => Path.GetDirectoryName(f) ?? string.Empty, StringComparer.OrdinalIgnoreCase))
        {
            var names = VideoNames(folder);
            result.AddRange(folder.Where(f => Path.GetFileNameWithoutExtension(f) is { } stem && names.Contains(stem)));
        }

        return result;
    }

    /// <summary>
    /// The language in the name of a subtitle file of the video <paramref name="videoName"/>: "Talk.en.vtt" is "en", and
    /// "Talk.vtt" is "und". A subtitle with a name of its own ("lesson-7.en.vtt") ends with the language, too.
    /// </summary>
    internal static string SubtitleLanguage(string? videoName, string file)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(file);
        if (videoName != null && name.Length > videoName.Length + 1 && name.StartsWith(videoName + ".", StringComparison.OrdinalIgnoreCase))
            return SubtitleTag(name[(videoName.Length + 1)..]);
        var tag = System.IO.Path.GetExtension(name).TrimStart('.');
        return !string.Equals(name, videoName, StringComparison.OrdinalIgnoreCase) && IsLanguageTag(tag) ? tag : "und";
    }

    /// <summary>One dubbed audio track or subtitle file of a video.</summary>
    internal sealed record Entry(string Path, string Language, bool IsSubtitles);

    /// <summary>
    /// The dubbed audio tracks and subtitles of a video among the files that belong to it, sorted by kind and language.
    /// A subtitle file without a language in its name ("Talk.srt") has the language "und".
    /// </summary>
    internal static IReadOnlyList<Entry> Of(string videoPath, IEnumerable<string> companions)
    {
        var stem = System.IO.Path.GetFileNameWithoutExtension(videoPath);
        var entries = new List<Entry>();
        foreach (var file in companions)
        {
            if (DubLanguageOf(file) is { } dub)
            {
                entries.Add(new Entry(file, dub, false));
                continue;
            }

            if (!SubtitleExtensions.Contains(System.IO.Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
                continue;
            entries.Add(new Entry(file, SubtitleLanguage(stem, file), true));
        }

        return entries
            .OrderBy(e => e.IsSubtitles)
            .ThenBy(e => e.Language, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
