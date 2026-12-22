using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>A part of a video, from <see cref="Start"/> to <see cref="End"/>.</summary>
public readonly record struct TimeRange(TimeSpan Start, TimeSpan End)
{
    public TimeSpan Length => End - Start;
}

/// <summary>
/// The pure parts of cutting a video with FFmpeg: which parts to keep when slices are removed, where timestamps move
/// to, the FFmpeg arguments and the clip file names. <see cref="VideoCutService"/> runs them.
/// </summary>
public static class VideoCutPlan
{
    /// <summary>The folder clips of a video go to, beside it: <c>&lt;video file name&gt; - clips</c>.</summary>
    public static string ClipsFolder(string sourceFile)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(sourceFile)) ?? ".";
        return Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(sourceFile)} - clips");
    }

    /// <summary>The folder clips of a video go to, as chosen in Settings; <paramref name="downloadFolder"/> holds the Video clips folder.</summary>
    public static string ClipsFolder(string sourceFile, ClipDestination destination, string downloadFolder) => destination switch
    {
        ClipDestination.WithVideo => Path.GetDirectoryName(Path.GetFullPath(sourceFile)) ?? ".",
        ClipDestination.ClipsFolder => Path.Combine(downloadFolder, SharedFolderName),
        ClipDestination.ClipsFolderPerVideo => Path.Combine(downloadFolder, SharedFolderName, Path.GetFileNameWithoutExtension(sourceFile)),
        _ => ClipsFolder(sourceFile)
    };

    /// <summary>The folder in the download folder that holds clips of all videos (Tartube's Video Clips folder).</summary>
    public const string SharedFolderName = "Video clips";

    /// <summary>
    /// A clip's file name as chosen in Settings, by default its number and its title, and the video's extension. A clip
    /// without a title is named by its times. Safe on every system.
    /// </summary>
    public static string ClipFileName(int number, string? clipTitle, string videoTitle, TimeRange range, string extension,
        ClipNameFormat format = ClipNameFormat.NumberTitle)
    {
        var count = $"{number:00}";
        var times = $"({FileTime(range.Start)}-{FileTime(range.End)})";
        var untitled = string.IsNullOrWhiteSpace(clipTitle);

        // Each part is shortened by itself, so a long title never cuts off the number behind it
        var title = Shorten(untitled ? $"{videoTitle} {times}" : clipTitle!, 120);
        var video = Shorten(videoTitle, 80);
        var titleAfterVideo = Shorten(untitled ? times : clipTitle!, 80);
        var name = format switch
        {
            ClipNameFormat.Number => count,
            ClipNameFormat.Title => title,
            ClipNameFormat.TitleNumber => $"{title} {count}",
            ClipNameFormat.VideoNumber => $"{video} {count}",
            ClipNameFormat.VideoTitle => $"{video} {titleAfterVideo}",
            ClipNameFormat.VideoNumberTitle => $"{video} {count} {titleAfterVideo}",
            ClipNameFormat.VideoTitleNumber => $"{video} {titleAfterVideo} {count}",
            _ => $"{count} {title}"
        };
        return name + extension;
    }

    private static string Shorten(string name, int length)
    {
        var safe = SafeFileName(name);
        if (safe.Length <= length)
            return safe;
        // Not in the middle of a character that takes two places, such as an emoji
        if (char.IsHighSurrogate(safe[length - 1]))
            length--;
        return safe[..length].TrimEnd(' ', '.');
    }

    /// <summary>The title of a clip in the library: its own, or the video's with the times.</summary>
    public static string ClipTitle(string? clipTitle, string videoTitle, TimeRange range) =>
        string.IsNullOrWhiteSpace(clipTitle)
            ? $"{videoTitle} ({VideoTimestamps.FormatTime(range.Start)}-{VideoTimestamps.FormatTime(range.End)})"
            : clipTitle.Trim();

    /// <summary>A path that does not exist yet: <paramref name="path"/>, or with " (2)", " (3)"… before the extension.</summary>
    public static string UniquePath(string path, Func<string, bool>? exists = null)
    {
        exists ??= p => File.Exists(p) || Directory.Exists(p);
        if (!exists(path))
            return path;

        var folder = Path.GetDirectoryName(path) ?? string.Empty;
        var name = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        for (var i = 2; ; i++)
        {
            var candidate = Path.Combine(folder, $"{name} ({i}){extension}");
            if (!exists(candidate))
                return candidate;
        }
    }

    /// <summary>Replaces the characters that Windows, macOS or Linux do not allow in a file name.</summary>
    public static string SafeFileName(string name)
    {
        var text = new StringBuilder(name.Length);
        foreach (var c in name)
            text.Append(c < 32 || "<>:\"/\\|?*".Contains(c) ? '_' : c);
        var safe = text.ToString().Trim().TrimEnd('.');
        return safe.Length == 0 ? "clip" : safe;
    }

    /// <summary>
    /// The ranges given, cut to the video (0 to <paramref name="duration"/>), sorted, with overlapping or touching
    /// ranges joined. Ranges without an end run to the end of the video; empty ranges are dropped.
    /// </summary>
    public static IReadOnlyList<TimeRange> Normalize(IEnumerable<VideoTimestamp> ranges, TimeSpan duration)
    {
        var list = ranges
            .Select(r => new TimeRange(Clamp(r.Start, duration), Clamp(r.End ?? duration, duration)))
            .Where(r => r.End > r.Start)
            .OrderBy(r => r.Start)
            .ToList();

        var joined = new List<TimeRange>();
        foreach (var range in list)
        {
            if (joined.Count > 0 && range.Start <= joined[^1].End)
            {
                var last = joined[^1];
                joined[^1] = last with { End = range.End > last.End ? range.End : last.End };
            }
            else
            {
                joined.Add(range);
            }
        }

        return joined;
    }

    /// <summary>The parts of a video that stay when <paramref name="removed"/> (from <see cref="Normalize"/>) are cut out.</summary>
    public static IReadOnlyList<TimeRange> Kept(IReadOnlyList<TimeRange> removed, TimeSpan duration)
    {
        var kept = new List<TimeRange>();
        var position = TimeSpan.Zero;
        foreach (var range in removed)
        {
            if (range.Start > position)
                kept.Add(new TimeRange(position, range.Start));
            if (range.End > position)
                position = range.End;
        }

        if (duration > position)
            kept.Add(new TimeRange(position, duration));

        // Parts shorter than a tenth of a second are a rounding of the times, not something to keep
        return kept.Where(k => k.Length >= TimeSpan.FromMilliseconds(100)).ToList();
    }

    /// <summary>
    /// Where a time of the video is once <paramref name="removed"/> (sorted, not overlapping) are cut out: earlier by
    /// all that was removed before it. A time inside a removed part moves to where that part was.
    /// </summary>
    public static TimeSpan Shift(TimeSpan time, IReadOnlyList<TimeRange> removed)
    {
        var shifted = time;
        foreach (var range in removed)
        {
            if (time >= range.End)
                shifted -= range.Length;
            else if (time > range.Start)
                shifted -= time - range.Start;
        }

        return shifted < TimeSpan.Zero ? TimeSpan.Zero : shifted;
    }

    /// <summary>
    /// The timestamps of a video once <paramref name="removed"/> are cut out: those that start inside a removed part
    /// are dropped, the rest move earlier, and ends follow.
    /// </summary>
    public static IReadOnlyList<VideoTimestamp> ShiftTimestamps(IEnumerable<VideoTimestamp> timestamps, IReadOnlyList<TimeRange> removed)
    {
        var result = new List<VideoTimestamp>();
        foreach (var stamp in timestamps)
        {
            if (removed.Any(r => stamp.Start >= r.Start && stamp.Start < r.End))
                continue;

            var start = Shift(stamp.Start, removed);
            TimeSpan? end = stamp.End is { } e ? Shift(e, removed) : null;
            result.Add(new VideoTimestamp(start, end > start ? end : null, stamp.Title));
        }

        return result;
    }

    /// <summary>
    /// FFmpeg arguments that write the part <paramref name="start"/> to <paramref name="end"/> (null: to the end) of
    /// <paramref name="source"/> to <paramref name="output"/>. A stream copy is fast and lossless but starts at the
    /// key frame before <paramref name="start"/>; <paramref name="reEncode"/> cuts at the exact time.
    /// </summary>
    public static IReadOnlyList<string> CutArguments(string source, TimeSpan start, TimeSpan? end, string output, bool reEncode)
    {
        var args = new List<string> { "-hide_banner", "-nostdin", "-loglevel", "error", "-y", "-ss", Seconds(start), "-i", source };
        if (end is { } e && e > start)
        {
            args.Add("-t");
            args.Add(Seconds(e - start));
        }

        // Video without cover pictures, then every audio and subtitle track; the video's chapters do not fit a part of it
        args.AddRange(["-map", "0:V?", "-map", "0:a?", "-map", "0:s?", "-map_metadata", "0", "-map_chapters", "-1"]);
        if (reEncode)
        {
            // The container's usual codecs, chosen by FFmpeg, at a high quality; subtitles are copied
            args.AddRange(["-crf", "20", "-c:s", "copy"]);
        }
        else
        {
            args.AddRange(["-c", "copy", "-avoid_negative_ts", "make_zero"]);
        }

        AddContainerOptions(args, output);
        args.Add(output);
        return args;
    }

    /// <summary>FFmpeg arguments that join the files listed in <paramref name="listFile"/> (see <see cref="ConcatList"/>).</summary>
    public static IReadOnlyList<string> ConcatArguments(string listFile, string output)
    {
        var args = new List<string>
        {
            "-hide_banner", "-nostdin", "-loglevel", "error", "-y", "-f", "concat", "-safe", "0", "-i", listFile, "-map", "0", "-c", "copy"
        };
        AddContainerOptions(args, output);
        args.Add(output);
        return args;
    }

    /// <summary>The list file of FFmpeg's concat demuxer: one <c>file '…'</c> line per part, quotes escaped.</summary>
    public static string ConcatList(IEnumerable<string> files)
    {
        var text = new StringBuilder("ffconcat version 1.0\n");
        foreach (var file in files)
            text.Append("file '").Append(file.Replace("\\", "/").Replace("'", "'\\''")).Append("'\n");
        return text.ToString();
    }

    /// <summary>Seconds with up to three decimals, as FFmpeg reads them.</summary>
    public static string Seconds(TimeSpan time) =>
        Math.Max(0, time.TotalSeconds).ToString("0.###", CultureInfo.InvariantCulture);

    private static void AddContainerOptions(List<string> args, string output)
    {
        var extension = Path.GetExtension(output);
        if (extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase) || extension.Equals(".m4v", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".mov", StringComparison.OrdinalIgnoreCase) || extension.Equals(".m4a", StringComparison.OrdinalIgnoreCase))
        {
            args.Add("-movflags");
            args.Add("+faststart");
        }
    }

    private static TimeSpan Clamp(TimeSpan time, TimeSpan duration) =>
        time < TimeSpan.Zero ? TimeSpan.Zero : time > duration ? duration : time;

    private static string FileTime(TimeSpan time) => VideoTimestamps.FormatTime(time).Replace(':', '.');
}
