using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// One timestamp of a video, like an entry of Tartube's <c>media.Video.stamp_list</c>: where it starts, where it
/// ends (null: at the next timestamp, or the end of the video) and its title (may be empty).
/// </summary>
public sealed record VideoTimestamp(TimeSpan Start, TimeSpan? End, string Title);

/// <summary>A line of the timestamp text that could not be read, counted from 1.</summary>
public sealed record TimestampLineError(int LineNumber, string Line);

/// <summary>Where a video's timestamps were read from.</summary>
public enum TimestampSource
{
    None,
    Saved,
    Chapters,
    Description
}

/// <summary>
/// Reads and writes a video's timestamps, the source of the clip and slice choices (Tartube: the Timestamps tab of the
/// video window, <c>utils.extract_timestamps_from_descrip</c>, and the <c>chapters</c> of the .info.json).
/// <para>
/// The text form, one timestamp a line, is what the Timestamps, Create clips and Remove slices windows edit:
/// <c>1:30 Intro</c>, or with an end, <c>1:30-2:45 Intro</c>. Times are <c>s</c>, <c>m:ss</c> or <c>h:mm:ss</c>, with
/// optional fractions of a second.
/// </para>
/// </summary>
public static class VideoTimestamps
{
    private const string TimePattern = @"(?:\d{1,3}:)?\d{1,2}:\d{2}(?:[.,]\d{1,3})?";

    // A time at the start of a description line: "0:00 Intro", "[01:30] - Topic", "1. 02:00 Topic"
    private static readonly Regex DescriptionTimeFirst = new(
        @"^\s*(?:\d{1,3}[.)]\s+)?[\[(]?(?<time>" + TimePattern + @")[\])]?(?:\s*[-–—~]\s*[\[(]?(?<end>" + TimePattern + @")[\])]?)?\s*[-–—:|.)]*\s*(?<title>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // A time at the end of a description line: "Intro - 0:00", "Topic (01:30)"
    private static readonly Regex DescriptionTimeLast = new(
        @"^\s*(?<title>.*?)\s*[-–—:|]?\s*[\[(]?(?<time>" + TimePattern + @")[\])]?\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // A line of the text form: "90 Title", "1:30 Title", "1:30-2:45 Title", "1:30 - 2:45 Title"
    private static readonly Regex EditorLine = new(
        @"^\s*(?<time>(?:\d{1,3}:){0,2}\d+(?:[.,]\d{1,3})?)(?:\s*[-–—]\s*(?<end>(?:\d{1,3}:){0,2}\d+(?:[.,]\d{1,3})?))?(?:\s+(?<title>.*?))?\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    /// <summary>
    /// Reads a time: <c>90</c>, <c>1:30</c>, <c>1:02:03</c>, <c>1:30.5</c>. Minutes and seconds after the first part
    /// must be below 60. False for anything else.
    /// </summary>
    public static bool TryParseTime(string? text, out TimeSpan time)
    {
        time = TimeSpan.Zero;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var parts = text.Trim().Replace(',', '.').Split(':');
        if (parts.Length > 3)
            return false;

        double total = 0;
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            var last = i == parts.Length - 1;
            if (part.Length == 0 || (!last && part.Contains('.')))
                return false;
            if (!double.TryParse(part, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) || value < 0)
                return false;
            if (i > 0 && value >= 60)
                return false;
            total = total * 60 + value;
        }

        if (total > TimeSpan.MaxValue.TotalSeconds / 2)
            return false;

        time = TimeSpan.FromSeconds(total);
        return true;
    }

    /// <summary><c>m:ss</c> under an hour, <c>h:mm:ss</c> from an hour, with milliseconds when there are any.</summary>
    public static string FormatTime(TimeSpan time)
    {
        if (time < TimeSpan.Zero)
            time = TimeSpan.Zero;

        var text = time.TotalHours >= 1
            ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}"
            : $"{time.Minutes}:{time.Seconds:00}";
        return time.Milliseconds > 0 ? $"{text}.{time.Milliseconds:000}".TrimEnd('0') : text;
    }

    /// <summary>
    /// The timestamps written in a description, one a line with the time first or last (Tartube:
    /// <c>video_timestamps_extract_descrip_flag</c>). Needs at least two, so a lone time in the text is not taken
    /// for a list. Sorted by start; a time given twice is kept once.
    /// </summary>
    public static IReadOnlyList<VideoTimestamp> FromDescription(string? description)
    {
        if (string.IsNullOrWhiteSpace(description))
            return [];

        var found = new List<VideoTimestamp>();
        foreach (var raw in description.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var match = DescriptionTimeFirst.Match(line);
            if (!match.Success)
                match = DescriptionTimeLast.Match(line);
            if (!match.Success || !TryParseTime(match.Groups["time"].Value, out var start))
                continue;

            TimeSpan? end = match.Groups["end"].Success && TryParseTime(match.Groups["end"].Value, out var e) && e > start ? e : null;
            found.Add(new VideoTimestamp(start, end, CleanTitle(match.Groups["title"].Value)));
        }

        var unique = found.GroupBy(t => t.Start).Select(g => g.First()).OrderBy(t => t.Start).ToList();
        return unique.Count >= 2 ? unique : [];
    }

    /// <summary>The <c>chapters</c> of a yt-dlp .info.json (start_time, end_time, title). Empty when there are none.</summary>
    public static IReadOnlyList<VideoTimestamp> FromInfoJson(string? json) => ReadChapters(json, "chapters");

    /// <summary>
    /// The parts SponsorBlock marked in a yt-dlp .info.json (<c>sponsorblock_chapters</c>, written when downloads mark
    /// them). Single points, such as the highlight, are not parts and are left out.
    /// </summary>
    public static IReadOnlyList<VideoTimestamp> SponsorBlockFromInfoJson(string? json) =>
        ReadChapters(json, "sponsorblock_chapters").Where(t => t.End != null).ToList();

    private static IReadOnlyList<VideoTimestamp> ReadChapters(string? json, string name)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty(name, out var chapters) || chapters.ValueKind != JsonValueKind.Array)
                return [];

            var list = new List<VideoTimestamp>();
            foreach (var chapter in chapters.EnumerateArray())
            {
                if (chapter.ValueKind != JsonValueKind.Object || !TryReadSeconds(chapter, "start_time", out var start))
                    continue;

                TimeSpan? end = TryReadSeconds(chapter, "end_time", out var e) && e > start ? e : null;
                var title = chapter.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                list.Add(new VideoTimestamp(start, end, CleanTitle(title)));
            }

            return list.OrderBy(t => t.Start).ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>The <c>chapters</c> of the video's .info.json, read from disk. Empty when there is no file or no chapters.</summary>
    public static IReadOnlyList<VideoTimestamp> FromInfoJsonFile(string? path) => ReadInfoJsonFile(path, FromInfoJson);

    /// <summary>The parts SponsorBlock marked, from the video's .info.json. Empty when there is no file or no parts.</summary>
    public static IReadOnlyList<VideoTimestamp> SponsorBlockForVideo(Video video) =>
        ReadInfoJsonFile(video.InfoJsonPath ?? InfoJsonBeside(video.FilePath), SponsorBlockFromInfoJson);

    private static IReadOnlyList<VideoTimestamp> ReadInfoJsonFile(string? path, Func<string?, IReadOnlyList<VideoTimestamp>> read)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return [];

        try
        {
            return read(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LoggerService.ForContext(nameof(VideoTimestamps)).LogWarning("Could not read the chapters in {Path}: {Error}", path, ex.Message);
            return [];
        }
    }

    /// <summary>
    /// The timestamps to start from: the saved ones, else the .info.json chapters, else the description's
    /// (Tartube reads the description when there are no timestamps yet).
    /// </summary>
    public static (IReadOnlyList<VideoTimestamp> Timestamps, TimestampSource Source) ForVideo(Video video)
    {
        var saved = Deserialize(video.Timestamps);
        if (video.Timestamps != null)
            return (saved, TimestampSource.Saved);

        var chapters = FromInfoJsonFile(video.InfoJsonPath ?? InfoJsonBeside(video.FilePath));
        if (chapters.Count > 0)
            return (chapters, TimestampSource.Chapters);

        var described = FromDescription(video.Description);
        if (described.Count > 0)
            return (described, TimestampSource.Description);
        return (Array.Empty<VideoTimestamp>(), TimestampSource.None);
    }

    /// <summary>The timestamps in the video's details, not the saved ones: its .info.json chapters, else its description's.</summary>
    public static IReadOnlyList<VideoTimestamp> FromVideoDetails(Video video)
    {
        var chapters = FromInfoJsonFile(video.InfoJsonPath ?? InfoJsonBeside(video.FilePath));
        return chapters.Count > 0 ? chapters : FromDescription(video.Description);
    }

    /// <summary>The <c>.info.json</c> yt-dlp writes next to a video file, when it is there.</summary>
    public static string? InfoJsonBeside(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return null;

        var candidate = Path.ChangeExtension(filePath, ".info.json");
        return File.Exists(candidate) ? candidate : null;
    }

    /// <summary>
    /// Reads the text form. Blank lines are skipped; lines that are not a timestamp are returned in
    /// <paramref name="errors"/>. The result keeps the order written.
    /// </summary>
    public static IReadOnlyList<VideoTimestamp> ParseText(string? text, out IReadOnlyList<TimestampLineError> errors)
    {
        var list = new List<VideoTimestamp>();
        var bad = new List<TimestampLineError>();
        if (!string.IsNullOrEmpty(text))
        {
            var lines = text.Replace("\r\n", "\n").Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                var match = EditorLine.Match(line);
                if (!match.Success || !TryParseTime(match.Groups["time"].Value, out var start))
                {
                    bad.Add(new TimestampLineError(i + 1, line.Trim()));
                    continue;
                }

                TimeSpan? end = null;
                if (match.Groups["end"].Success)
                {
                    if (!TryParseTime(match.Groups["end"].Value, out var e) || e <= start)
                    {
                        bad.Add(new TimestampLineError(i + 1, line.Trim()));
                        continue;
                    }

                    end = e;
                }

                list.Add(new VideoTimestamp(start, end, CleanTitle(match.Groups["title"].Value)));
            }
        }

        errors = bad;
        return list;
    }

    /// <summary>The text form, one timestamp a line; an end is written only when there is one.</summary>
    public static string ToText(IEnumerable<VideoTimestamp> timestamps)
    {
        var text = new StringBuilder();
        foreach (var stamp in timestamps)
        {
            if (text.Length > 0)
                text.Append('\n');
            text.Append(FormatTime(stamp.Start));
            if (stamp.End is { } end)
                text.Append('-').Append(FormatTime(end));
            if (stamp.Title.Length > 0)
                text.Append(' ').Append(stamp.Title);
        }

        return text.ToString();
    }

    /// <summary>
    /// Sorted by start, with every end filled: the next timestamp's start, or <paramref name="duration"/> for the last
    /// (left empty when the length is not known). Timestamps at or after the end of the video are dropped.
    /// </summary>
    public static IReadOnlyList<VideoTimestamp> WithEnds(IEnumerable<VideoTimestamp> timestamps, TimeSpan? duration)
    {
        var sorted = timestamps.Where(t => duration is not { } d || t.Start < d).OrderBy(t => t.Start).ToList();
        var result = new List<VideoTimestamp>(sorted.Count);
        for (var i = 0; i < sorted.Count; i++)
        {
            var stamp = sorted[i];
            var end = stamp.End
                      ?? (i + 1 < sorted.Count && sorted[i + 1].Start > stamp.Start ? sorted[i + 1].Start : duration);
            if (duration is { } length && end > length)
                end = length;
            result.Add(stamp with { End = end });
        }

        return result;
    }

    /// <summary>The JSON stored in <see cref="Video.Timestamps"/>.</summary>
    public static string Serialize(IEnumerable<VideoTimestamp> timestamps) =>
        JsonSerializer.Serialize(timestamps.Select(t => new StoredTimestamp(t.Start.TotalSeconds, t.End?.TotalSeconds, t.Title)), JsonOptions);

    /// <summary>The timestamps stored in <see cref="Video.Timestamps"/>; empty for none or unreadable JSON.</summary>
    public static IReadOnlyList<VideoTimestamp> Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];

        try
        {
            return (JsonSerializer.Deserialize<List<StoredTimestamp>>(json, JsonOptions) ?? [])
                .Where(s => s.Start >= 0)
                .Select(s => new VideoTimestamp(TimeSpan.FromSeconds(s.Start),
                    s.End is { } end && end > s.Start ? TimeSpan.FromSeconds(end) : null, s.Title ?? string.Empty))
                .ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static bool TryReadSeconds(JsonElement element, string name, out TimeSpan time)
    {
        time = TimeSpan.Zero;
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number ||
            !value.TryGetDouble(out var seconds) || seconds < 0 || double.IsNaN(seconds) || double.IsInfinity(seconds))
            return false;

        time = TimeSpan.FromSeconds(seconds);
        return true;
    }

    private static string CleanTitle(string? title) =>
        Regex.Replace(title ?? string.Empty, @"\s+", " ").Trim().Trim('-', '–', '—', '|', ':').Trim();

    private sealed record StoredTimestamp(double Start, double? End, string? Title);
}
