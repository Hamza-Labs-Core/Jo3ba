using System;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// Represents a video/audio format conversion preset with encoding parameters
/// </summary>
public class ConversionPreset : ShownItem
{
    /// <summary>
    /// User-friendly name for this preset
    /// </summary>
    public required string Name { get; set; }

    /// <summary>
    /// Output container format (mp4, mkv, webm, mp3, m4a, etc.)
    /// </summary>
    public required string OutputFormat { get; set; }

    /// <summary>
    /// Video codec (h264, h265, vp9, av1, null for audio-only)
    /// </summary>
    public string? VideoCodec { get; set; }

    /// <summary>
    /// Audio codec (aac, opus, mp3, flac)
    /// </summary>
    public string? AudioCodec { get; set; }

    /// <summary>
    /// Video bitrate (e.g., "5M", "2000k")
    /// </summary>
    public string? VideoBitrate { get; set; }

    /// <summary>
    /// Audio bitrate (e.g., "192k", "320k")
    /// </summary>
    public string? AudioBitrate { get; set; }

    /// <summary>
    /// Output resolution (e.g., "1920x1080", "1280x720")
    /// </summary>
    public string? Resolution { get; set; }

    /// <summary>
    /// Constant Rate Factor for quality-based encoding (0-51, lower = better quality)
    /// Typically 18-28 for h264, 15-35 for h265
    /// </summary>
    public int? CRF { get; set; }

    /// <summary>
    /// Additional FFmpeg command-line arguments
    /// </summary>
    public string? AdditionalArgs { get; set; }

    /// <summary>
    /// The rest of the option set this comes from (output kind, two passes, optimisations…), or null for a built-in preset.
    /// </summary>
    public FFmpegOptionSet? Options { get; set; }

    /// <summary>
    /// Validates the preset configuration
    /// </summary>
    /// <returns>True if preset is valid, false otherwise</returns>
    public bool IsValid()
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(OutputFormat))
        {
            return false;
        }

        // Audio-only formats must not have video codec
        var audioOnlyFormats = new[] { "mp3", "m4a", "aac", "opus", "flac", "wav", "ogg" };
        if (Array.Exists(audioOnlyFormats, f => f.Equals(OutputFormat, StringComparison.OrdinalIgnoreCase)))
        {
            if (!string.IsNullOrEmpty(VideoCodec))
            {
                return false;
            }
        }

        // CRF must be in valid range if specified
        if (CRF.HasValue && (CRF.Value < 0 || CRF.Value > 51))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Built-in preset: MP4 with H.264 codec (widely compatible)
    /// </summary>
    public static ConversionPreset MP4_H264 => new()
    {
        Name = "MP4 (H.264)",
        OutputFormat = "mp4",
        VideoCodec = "libx264",
        AudioCodec = "aac",
        AudioBitrate = "192k",
        CRF = 23,
        AdditionalArgs = "-preset medium -movflags +faststart"
    };

    /// <summary>
    /// Built-in preset: MP4 with H.265/HEVC codec (better compression, smaller files)
    /// </summary>
    public static ConversionPreset MP4_H265 => new()
    {
        Name = "MP4 (H.265)",
        OutputFormat = "mp4",
        VideoCodec = "libx265",
        AudioCodec = "aac",
        AudioBitrate = "192k",
        CRF = 28,
        AdditionalArgs = "-preset medium -movflags +faststart"
    };

    /// <summary>
    /// Built-in preset: WebM with VP9 codec (open format, good for web)
    /// </summary>
    public static ConversionPreset WebM_VP9 => new()
    {
        Name = "WebM (VP9)",
        OutputFormat = "webm",
        VideoCodec = "libvpx-vp9",
        AudioCodec = "libopus",
        AudioBitrate = "128k",
        CRF = 31,
        AdditionalArgs = "-b:v 0 -deadline good -cpu-used 1"
    };

    /// <summary>
    /// Built-in preset: MP3 audio-only (widely compatible)
    /// </summary>
    public static ConversionPreset AudioOnly_MP3 => new()
    {
        Name = "Audio Only (MP3)",
        OutputFormat = "mp3",
        VideoCodec = null,
        AudioCodec = "libmp3lame",
        AudioBitrate = "320k",
        AdditionalArgs = "-q:a 0"
    };

    /// <summary>
    /// Built-in preset: M4A audio-only with AAC codec (high quality)
    /// </summary>
    public static ConversionPreset AudioOnly_AAC => new()
    {
        Name = "Audio Only (AAC)",
        OutputFormat = "m4a",
        VideoCodec = null,
        AudioCodec = "aac",
        AudioBitrate = "256k",
        AdditionalArgs = "-q:a 2"
    };

    /// <summary>
    /// Built-in preset: MP4 720p (smaller file size)
    /// </summary>
    public static ConversionPreset MP4_720p => new()
    {
        Name = "MP4 720p",
        OutputFormat = "mp4",
        VideoCodec = "libx264",
        AudioCodec = "aac",
        AudioBitrate = "128k",
        Resolution = "1280x720",
        CRF = 23,
        AdditionalArgs = "-preset medium -movflags +faststart"
    };

    /// <summary>
    /// Built-in preset: MP4 1080p (high quality)
    /// </summary>
    public static ConversionPreset MP4_1080p => new()
    {
        Name = "MP4 1080p",
        OutputFormat = "mp4",
        VideoCodec = "libx264",
        AudioCodec = "aac",
        AudioBitrate = "192k",
        Resolution = "1920x1080",
        CRF = 21,
        AdditionalArgs = "-preset medium -movflags +faststart"
    };

    /// <summary>
    /// Get all built-in presets
    /// </summary>
    public static ConversionPreset[] GetBuiltInPresets() => new[]
    {
        MP4_H264,
        MP4_H265,
        WebM_VP9,
        AudioOnly_MP3,
        AudioOnly_AAC,
        MP4_720p,
        MP4_1080p
    };
}
