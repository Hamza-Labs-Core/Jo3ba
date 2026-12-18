using System;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// A saved set of FFmpeg options for <b>Convert format…</b> (Tartube's FFmpeg options managers): the codecs and
/// quality of a preset, the encoder speed, extra arguments and how the converted file is named. Kept in Settings, so a
/// settings export shares them.
/// </summary>
public sealed class FFmpegOptionSet
{
    /// <summary>The fastest to the slowest encoder speeds (x264 and x265 <c>-preset</c>); faster makes bigger files.</summary>
    public static readonly string[] EncoderSpeeds =
        ["ultrafast", "superfast", "veryfast", "faster", "fast", "medium", "slow", "slower", "veryslow"];

    public string Name { get; set; } = string.Empty;
    public string OutputFormat { get; set; } = "mp4";
    public string? VideoCodec { get; set; }
    public string? AudioCodec { get; set; }
    public string? VideoBitrate { get; set; }
    public string? AudioBitrate { get; set; }
    public string? Resolution { get; set; }
    public int? Crf { get; set; }

    /// <summary>Extra FFmpeg arguments, as typed.</summary>
    public string? AdditionalArgs { get; set; }

    /// <summary>One of <see cref="EncoderSpeeds"/>, or empty for the arguments' own.</summary>
    public string? EncoderSpeed { get; set; }

    /// <summary>
    /// What is added to the file's name, before its extension; "{ext}" is the new extension. Empty adds "_{ext}".
    /// </summary>
    public string? FileNameEnding { get; set; }

    /// <summary>A preset to convert with.</summary>
    public ConversionPreset ToPreset() => new()
    {
        Name = Name,
        OutputFormat = OutputFormat,
        VideoCodec = VideoCodec,
        AudioCodec = AudioCodec,
        VideoBitrate = VideoBitrate,
        AudioBitrate = AudioBitrate,
        Resolution = Resolution,
        CRF = Crf,
        AdditionalArgs = AdditionalArgs
    };

    /// <summary>The set that saves <paramref name="preset"/> under <paramref name="name"/>.</summary>
    public static FFmpegOptionSet From(string name, ConversionPreset preset, string? additionalArgs, string? encoderSpeed, string? fileNameEnding) => new()
    {
        Name = name.Trim(),
        OutputFormat = preset.OutputFormat,
        VideoCodec = preset.VideoCodec,
        AudioCodec = preset.AudioCodec,
        VideoBitrate = preset.VideoBitrate,
        AudioBitrate = preset.AudioBitrate,
        Resolution = preset.Resolution,
        Crf = preset.CRF,
        AdditionalArgs = string.IsNullOrWhiteSpace(additionalArgs) ? null : additionalArgs.Trim(),
        EncoderSpeed = string.IsNullOrWhiteSpace(encoderSpeed) ? null : encoderSpeed.Trim(),
        FileNameEnding = string.IsNullOrEmpty(fileNameEnding) ? null : fileNameEnding
    };

    public FFmpegOptionSet Clone() => (FFmpegOptionSet)MemberwiseClone();

    public override string ToString() => Name;

    /// <summary>
    /// <paramref name="arguments"/> with its <c>-preset</c> replaced by <paramref name="speed"/> (added when it has
    /// none); unchanged when no speed is chosen.
    /// </summary>
    public static string? WithEncoderSpeed(string? arguments, string? speed)
    {
        if (string.IsNullOrWhiteSpace(speed))
            return arguments;

        var parts = (arguments ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var index = Array.FindIndex(parts, p => p == "-preset");
        if (index >= 0 && index + 1 < parts.Length)
        {
            parts[index + 1] = speed.Trim();
            return string.Join(' ', parts);
        }

        return string.Join(' ', parts.Length == 0 ? ["-preset", speed.Trim()] : [.. parts, "-preset", speed.Trim()]);
    }

    /// <summary>
    /// The converted file's name without folder: <paramref name="stem"/>, then <paramref name="ending"/> ("{ext}"
    /// becomes <paramref name="extension"/>; empty is "_{ext}"), then the extension. Characters a file name can't have
    /// are left out of the ending.
    /// </summary>
    public static string FileName(string stem, string? ending, string extension)
    {
        var ext = extension.TrimStart('.');
        var text = (string.IsNullOrEmpty(ending) ? "_{ext}" : ending).Replace("{ext}", ext, StringComparison.OrdinalIgnoreCase);
        var invalid = System.IO.Path.GetInvalidFileNameChars();
        var safe = new string(Array.FindAll(text.ToCharArray(), c => Array.IndexOf(invalid, c) < 0 && c is not ('/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|')));
        return $"{stem}{safe}.{ext}";
    }
}
