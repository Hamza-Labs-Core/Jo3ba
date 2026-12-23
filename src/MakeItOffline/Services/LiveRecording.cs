using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using MakeItOffline.Avalonia.Models;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// What makes a download a livestream recording: its yt-dlp options, its progress (time and size recorded instead
/// of a percentage), and keeping what was recorded when it is stopped.
/// </summary>
public static partial class LiveRecording
{
    /// <summary>How long yt-dlp waits between looks at a stream that has not started, in seconds.</summary>
    public const string WaitForVideo = "60-300";

    /// <summary>
    /// The options of a recording: from the start of the stream when the setting says so, MPEG-TS so that an
    /// interrupted recording stays playable, and waiting for an upcoming stream to start. Nothing for other downloads.
    /// </summary>
    public static void ApplyOptions(OptionSet options, DownloadItem item, LivestreamSettings? settings)
    {
        if (!item.IsLiveRecording)
            return;

        settings ??= new LivestreamSettings();
        if (settings.RecordFromStart)
            options.AddCustomOption("--live-from-start", true);
        options.AddCustomOption("--hls-use-mpegts", true);
        if (item.IsWaitingForStream)
            options.AddCustomOption("--wait-for-video", WaitForVideo);
    }

    /// <summary>
    /// Reads a progress line of a recording: yt-dlp's "[download] 1.50MiB at 1.00MiB/s (00:00:03)" or FFmpeg's
    /// "size=  1536kB time=00:00:03.00 bitrate=...". There is no percentage: a stream has no known end.
    /// </summary>
    public static bool TryParseProgress(string line, out long bytes, out TimeSpan recorded, out long? bytesPerSecond) =>
        TryParseProgress(line, out bytes, out recorded, out bytesPerSecond, out _);

    /// <param name="stream">The number before the line when picture and sound are recorded at once ("2: [download] ..."), else 0.</param>
    internal static bool TryParseProgress(string line, out long bytes, out TimeSpan recorded, out long? bytesPerSecond, out int stream)
    {
        stream = 0;
        bytes = 0;
        recorded = TimeSpan.Zero;
        bytesPerSecond = null;

        var match = YtDlpProgressPattern().Match(line);
        if (match.Success)
        {
            var size = YtDlpOutput.ParseSize(match.Groups["size"].Value);
            var time = YtDlpOutput.ParseTime(match.Groups["time"].Value);
            if (size == null || time == null)
                return false;
            bytes = size.Value;
            recorded = time.Value;
            bytesPerSecond = YtDlpOutput.ParseSize(match.Groups["speed"].Value);
            _ = int.TryParse(match.Groups["stream"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out stream);
            return true;
        }

        match = FfmpegProgressPattern().Match(line);
        if (match.Success &&
            long.TryParse(match.Groups["kb"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var kilobytes) &&
            TimeSpan.TryParse(match.Groups["time"].Value, CultureInfo.InvariantCulture, out var ffmpegTime))
        {
            bytes = kilobytes * 1024;
            recorded = ffmpegTime;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Keeps what a stopped recording wrote: the largest unfinished file becomes the recording, without ".part" and
    /// as ".ts" when it was written as MPEG-TS. Returns its path, or null when nothing was recorded.
    /// </summary>
    /// <param name="mpegts">Whether it was written as MPEG-TS; null looks at the file.</param>
    public static string? KeepStoppedRecording(IEnumerable<string> unfinishedFiles, bool? mpegts)
    {
        var largest = unfinishedFiles
            .Where(File.Exists)
            .Select(f => new FileInfo(f))
            .Where(f => f.Length > 0)
            .OrderByDescending(f => f.Length)
            .FirstOrDefault();
        if (largest == null)
            return null;

        var path = largest.FullName;
        var target = path.EndsWith(".part", StringComparison.OrdinalIgnoreCase) ? path[..^".part".Length] : path;
        if (mpegts ?? IsMpegTs(path))
            target = Path.ChangeExtension(target, ".ts");
        if (string.Equals(target, path, StringComparison.OrdinalIgnoreCase))
            return path;

        // An earlier recording with the same name stays
        var (folder, name, extension) = (Path.GetDirectoryName(target) ?? string.Empty, Path.GetFileNameWithoutExtension(target), Path.GetExtension(target));
        for (var n = 2; File.Exists(target); n++)
            target = Path.Combine(folder, $"{name} ({n}){extension}");

        File.Move(path, target);
        return target;
    }

    /// <summary>MPEG-TS is made of 188-byte packets that each start with 0x47.</summary>
    private static bool IsMpegTs(string path)
    {
        const int Packet = 188;
        var start = new byte[Packet + 1];
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false) == start.Length && start[0] == 0x47 && start[Packet] == 0x47;
    }

    /// <summary>
    /// Shows a recording's progress on its row as yt-dlp prints it, then passes each line on.
    /// </summary>
    internal sealed class ProgressOutput(DownloadItem item, IProgress<string> inner) : IProgress<string>
    {
        // Picture and sound recorded at once each have their own lines: the row shows both together
        private readonly Dictionary<int, (long Bytes, long? Speed)> _streams = [];

        public void Report(string value)
        {
            if (TryParseProgress(value, out var bytes, out var recorded, out var speed, out var stream))
            {
                if (stream > 0)
                {
                    _streams[stream] = (bytes, speed);
                    bytes = _streams.Values.Sum(s => s.Bytes);
                    speed = _streams.Values.Sum(s => s.Speed);
                }

                item.IsWaitingForStream = false;
                item.IsRecordingProcessed = false;
                item.RecordedDuration = recorded;
                item.DownloadedBytes = bytes;
                if (speed != null)
                    item.DownloadSpeedBytesPerSecond = speed.Value;
                item.ProgressInfo = item.RecordingText ?? "Recording";
            }
            else if (PostProcessingPattern().IsMatch(value))
            {
                item.IsRecordingProcessed = true;
            }
            else if (value.StartsWith("[wait]", StringComparison.Ordinal))
            {
                item.ProgressInfo = item.RecordingText ?? "Waiting for stream";
            }

            inner.Report(value);
        }
    }

    // The steps yt-dlp runs on a finished file. Lines of the site ("[youtube] ...") also come during a recording
    [GeneratedRegex(@"^\[(?:Merger|Fixup\w*|VideoRemuxer|VideoConvertor|ExtractAudio|Metadata|EmbedSubtitle|EmbedThumbnail|ThumbnailsConvertor|SubtitlesConvertor|ModifyChapters|SplitChapters|SponsorBlock|MoveFiles|Exec)\]")]
    private static partial Regex PostProcessingPattern();

    [GeneratedRegex(@"^(?:(?<stream>\d+): )?\[download\]\s+(?<size>~?\s*[\d.]+\s*[KMGT]?i?B)\s+at\s+(?<speed>\S+)\s+\((?<time>\d+(?::\d+)+)\)")]
    private static partial Regex YtDlpProgressPattern();

    [GeneratedRegex(@"size=\s*(?<kb>\d+)\s*[kK]i?B\s+time=(?<time>\d+:\d+:\d+(?:\.\d+)?)")]
    private static partial Regex FfmpegProgressPattern();
}
