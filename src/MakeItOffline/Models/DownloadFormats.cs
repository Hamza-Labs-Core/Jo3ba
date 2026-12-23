using System;
using System.Collections.Generic;
using System.Globalization;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// The qualities, containers and audio formats a download can ask yt-dlp for, the common ones first. Tartube's OGG and
/// 3GP containers are not here: yt-dlp does not make them (it stops at --merge-output-format 3gp).
/// </summary>
public static class DownloadFormats
{
    /// <summary>
    /// Qualities as a profile saves them: a height, or a height with "p60" for at most 60 frames per second
    /// (Tartube's 1080p60).
    /// </summary>
    public static IReadOnlyList<string> VideoQualities { get; } =
    [
        "best", "2160", "1440", "1080", "720", "480", "360", "worst",
        "4320", "240", "144", "4320p60", "2160p60", "1440p60", "1080p60", "720p60"
    ];

    public static IReadOnlyList<string> Containers { get; } = ["mp4", "mkv", "webm", "mov", "avi", "flv"];

    public static IReadOnlyList<string> AudioFormats { get; } = ["mp3", "m4a", "opus", "best", "aac", "vorbis", "flac", "wav"];

    /// <summary>
    /// Reads a quality such as "1080", "1080p" or "1080p60": the greatest height, and the greatest number of frames
    /// per second when it has one.
    /// </summary>
    public static bool TryParseQuality(string? quality, out int height, out int? framesPerSecond)
    {
        height = 0;
        framesPerSecond = null;
        if (string.IsNullOrWhiteSpace(quality))
            return false;

        var parts = quality.Trim().Split('p', 'P');
        if (parts.Length > 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out height) || height <= 0)
            return false;
        if (parts.Length == 1 || parts[1].Length == 0)
            return true;
        if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var frames) || frames <= 0)
            return false;
        framesPerSecond = frames;
        return true;
    }

    /// <summary>
    /// The yt-dlp format selector (-f) of a quality, or null when it is not a height. A video whose frame rate is not
    /// known is allowed ("&lt;=?"), as in Tartube.
    /// </summary>
    public static string? SelectorFor(string? quality)
    {
        if (!TryParseQuality(quality, out var height, out var frames))
            return null;
        var rate = frames is int fps ? $"[fps<=?{fps}]" : string.Empty;
        return $"bestvideo[height<={height}]{rate}+bestaudio/best[height<={height}]";
    }

    /// <summary>The extension of the file yt-dlp makes for an audio format: AAC is saved as .m4a and Vorbis as .ogg.</summary>
    public static string AudioExtension(string? format) => format?.Trim().ToLowerInvariant() switch
    {
        "aac" => "m4a",
        "vorbis" => "ogg",
        null or "" => "best",
        var other => other
    };

    /// <summary>
    /// Whether a picture can be embedded in the file. yt-dlp fails the whole download when it cannot: FLV and AVI
    /// videos, and WAV audio.
    /// </summary>
    public static bool CanHoldThumbnail(bool audioOnly, string? container, string? audioFormat) => audioOnly
        ? !string.Equals(audioFormat?.Trim(), "wav", StringComparison.OrdinalIgnoreCase)
        : container?.Trim().ToLowerInvariant() is not ("flv" or "avi");
}
