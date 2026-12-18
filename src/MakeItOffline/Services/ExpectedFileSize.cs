using System;
using System.Linq;
using YoutubeDLSharp.Metadata;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// How big yt-dlp expects a download to be, from the metadata of a video: the formats it picked (e.g. "137+140"),
/// else its largest format. Used by rules with a file size condition before a video is downloaded.
/// </summary>
public static class ExpectedFileSize
{
    /// <returns>Bytes, or null when yt-dlp listed no sizes.</returns>
    public static long? Of(VideoData? data)
    {
        if (data?.Formats is not { Length: > 0 } formats)
            return null;

        static long? SizeOf(FormatData format) => format.FileSize is > 0 ? format.FileSize
            : format.ApproximateFileSize is > 0 ? format.ApproximateFileSize : null;

        if (!string.IsNullOrWhiteSpace(data.FormatID))
        {
            var picked = data.FormatID.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(id => formats.FirstOrDefault(f => string.Equals(f.FormatId, id, StringComparison.Ordinal)))
                .ToList();
            if (picked.Count > 0 && picked.All(f => f != null && SizeOf(f) != null))
                return picked.Sum(f => SizeOf(f!)!.Value);
        }

        var sizes = formats.Select(SizeOf).Where(s => s != null).Select(s => s!.Value).ToList();
        return sizes.Count > 0 ? sizes.Max() : null;
    }
}
