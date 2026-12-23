using System;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MakeItOffline.Avalonia.Models;

/// <summary>What FFmpeg reads (Tartube's <c>input_mode</c>).</summary>
public enum FFmpegSource
{
    /// <summary>The downloaded video or audio file.</summary>
    Video,

    /// <summary>The video's thumbnail.</summary>
    Thumbnail
}

/// <summary>What FFmpeg makes (Tartube's <c>output_mode</c>; clips and slices have windows of their own).</summary>
public enum FFmpegOutput
{
    /// <summary>A video or audio file with the preset's codecs.</summary>
    Media,

    /// <summary>An animated GIF.</summary>
    Gif,

    /// <summary>The video joined with the audio file of the same name, without encoding either again.</summary>
    Merge,

    /// <summary>A picture: the thumbnail in another format, or a frame of the video.</summary>
    Thumbnail
}

/// <summary>What the H.264 and H.265 encoders optimise for (Tartube's Optimisations tab).</summary>
[Flags]
public enum FFmpegOptimisations
{
    None = 0,

    /// <summary>A key frame every 15 frames.</summary>
    FastSeek = 1,
    Film = 2,
    Animation = 4,
    Grain = 8,
    StillImage = 16,
    FastDecode = 32,

    /// <summary>The baseline profile, level 3.0; needs a rate factor above 0.</summary>
    OldDevices = 64,

    /// <summary>The headers at the start of the file.</summary>
    FastStart = 128,
    ZeroLatency = 256,

    All = 511
}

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

    // What follows is only written to a file when it is set, so that earlier versions still read the simple sets

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public FFmpegSource Source { get; set; }

    /// <summary>What is made; from a thumbnail always a picture, whatever is set (as in Tartube).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public FFmpegOutput Output
    {
        get => Source == FFmpegSource.Thumbnail ? FFmpegOutput.Thumbnail : _output;
        set => _output = value;
    }

    private FFmpegOutput _output;

    /// <summary>The extension of the new file; empty is the one of what is made.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? FileType { get; set; }

    /// <summary>Leaves the sound out.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NoAudio { get; set; }

    /// <summary>Reaches <see cref="VideoBitrate"/> on average, in two passes, instead of a fixed <see cref="Crf"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool TwoPass { get; set; }

    /// <summary>One of <see cref="HardwareDecoders"/>, or empty for none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? HardwareDecoding { get; set; }

    /// <summary>For a GIF: colours chosen for the video, instead of FFmpeg's standard ones.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool BetterPalette { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public FFmpegOptimisations Optimisations { get; set; }

    /// <summary>The highest bitrate in Mbit/s, or null for no limit.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public decimal? LimitMbps { get; set; }

    /// <summary>With <see cref="LimitMbps"/>: the seconds the receiver buffers; null is <see cref="DefaultBufferSeconds"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public decimal? LimitBufferSeconds { get; set; }

    /// <summary>A regular expression: what it matches in the new name becomes <see cref="NameReplacement"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? NameMatches { get; set; }

    /// <summary>The replacement; $1 or \1 is the first group.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? NameReplacement { get; set; }

    /// <summary>Gives the video's thumbnail the new file's name.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RenameThumbnail { get; set; }

    /// <summary>Moves the original to the Recycle Bin or Trash afterwards; the library then has the new file.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool DeleteOriginal { get; set; }

    /// <summary>Gives FFmpeg <see cref="AdditionalArgs"/> and nothing else.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OnlyAdditionalArgs { get; set; }

    /// <summary>The video encoders to choose from: on the processor, then on AMD and NVIDIA cards.</summary>
    public static readonly string[] VideoEncoders = ["libx264", "libx265", "h264_amf", "hevc_amf", "h264_nvenc", "hevc_nvenc"];

    public static readonly string[] HardwareDecoders = ["auto", "vdpau", "dxva2", "vaapi", "qsv"];

    public const decimal DefaultBufferSeconds = 2;

    /// <summary>The longest <see cref="NameMatches"/> and <see cref="NameReplacement"/>.</summary>
    public const int MaxPatternLength = 200;

    private static readonly TimeSpan PatternTimeout = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Whether the original goes: never the video after only a picture was taken from it.
    /// </summary>
    public bool DeletesOriginal() => DeleteOriginal && (Source == FFmpegSource.Thumbnail || Output != FFmpegOutput.Thumbnail);

    /// <summary>The extension of the file made from <paramref name="source"/>, without a dot.</summary>
    public string ExtensionFor(string source) =>
        Output == FFmpegOutput.Gif ? "gif"
        : !string.IsNullOrWhiteSpace(FileType) ? FileType.Trim().TrimStart('.').ToLowerInvariant()
        : Output switch
        {
            FFmpegOutput.Merge => ExtensionOf(source, "mp4"),
            FFmpegOutput.Thumbnail => Source == FFmpegSource.Thumbnail ? ExtensionOf(source, "jpg") : "jpg",
            _ => OutputFormat.TrimStart('.')
        };

    private static string ExtensionOf(string path, string otherwise) =>
        Path.GetExtension(path) is { Length: > 1 } extension ? extension[1..].ToLowerInvariant() : otherwise;

    /// <summary>Whether <see cref="NameMatches"/> can be used: empty, or a regular expression.</summary>
    public bool NamePatternIsValid()
    {
        if (string.IsNullOrEmpty(NameMatches))
            return true;
        if (NameMatches.Length > MaxPatternLength || NameReplacement?.Length > MaxPatternLength)
            return false;
        try
        {
            _ = new Regex(NameMatches);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// The new file's name without folder: the ending is added, then <see cref="NameMatches"/> is replaced. With a
    /// replacement an empty ending adds nothing. The name stays as it was when the replacement leaves nothing of it.
    /// </summary>
    public string FileNameFor(string source)
    {
        var extension = ExtensionFor(source);
        var stem = Path.GetFileNameWithoutExtension(source);
        if (string.IsNullOrEmpty(NameMatches) || !NamePatternIsValid())
            return FileName(stem, FileNameEnding, extension);

        var name = string.IsNullOrEmpty(FileNameEnding) ? stem : Path.GetFileNameWithoutExtension(FileName(stem, FileNameEnding, extension));
        try
        {
            // Tartube's (Python's) \1 is .NET's $1
            var replacement = Regex.Replace(NameReplacement ?? string.Empty, @"\\(\d{1,2})", "$${$1}");
            name = SafeName(Regex.Replace(name, NameMatches, replacement, RegexOptions.None, PatternTimeout)).Trim();
        }
        catch (RegexMatchTimeoutException)
        {
            // Too slow for this name: it keeps its name
        }

        return $"{(name.Length == 0 ? stem : name)}.{extension}";
    }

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
        AdditionalArgs = AdditionalArgs,
        Options = this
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
        return $"{stem}{SafeName(text)}.{ext}";
    }

    /// <summary><paramref name="text"/> without the characters a file name can't have.</summary>
    private static string SafeName(string text)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(text.Where(c => !invalid.Contains(c) && c is not ('/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|')).ToArray());
    }
}
