using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>The video of a download whose formats yt-dlp did not merge.</summary>
public partial class DownloadService
{
    /// <summary>
    /// With --allow-unplayable-formats yt-dlp merges nothing, but reports the merged file it did not make. Returns the
    /// file with the picture among those it saved ("Title.f137.mp4"), or null when the reported file is there or none
    /// has one.
    /// </summary>
    private async Task<string?> FindUnmergedVideoAsync(
        string? reportedPath, OptionSet options, OutputCaptureProgress output, VideoData? videoData, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(reportedPath) || File.Exists(reportedPath) ||
            options.CustomOptions?.Any(o => o.OptionStrings.Contains("--allow-unplayable-formats")) != true)
            return null;

        // yt-dlp's lines can lose letters of a name, so the folder is looked at too
        var saved = output.GetCapturedPaths().Where(IsFormatPart).Concat(PartsOf(reportedPath))
            .Where(File.Exists).Distinct(StringComparer.Ordinal).ToList();
        foreach (var path in saved)
        {
            if ((await CompletionVerifier.HasPictureAsync(path, cancellationToken) ?? IsVideoFormat(path, videoData)) != true)
                continue;
            _logger.LogInformation("The formats were not merged; the file with the picture is the video: Reported={Reported}, Video={Video}, Saved={Count}",
                reportedPath, path, saved.Count);
            return path;
        }

        return null;
    }

    private static IEnumerable<string> PartsOf(string path)
    {
        var folder = Path.GetDirectoryName(path);
        var start = Path.GetFileNameWithoutExtension(path) + ".f";
        return Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder).Where(file => Path.GetFileName(file).StartsWith(start, StringComparison.Ordinal) && IsFormatPart(file))
            : [];
    }

    /// <summary>What the video's details say about the format a file is named after, for when ffprobe gives no answer.</summary>
    private static bool? IsVideoFormat(string path, VideoData? videoData)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return videoData?.Formats?.FirstOrDefault(f => name.EndsWith(".f" + f.FormatId, StringComparison.Ordinal)) is { } format
            ? format.VideoCodec is { Length: > 0 } codec && codec != "none"
            : null;
    }
}
