using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>One run of FFmpeg: the options before the input, those after it, and whether it writes the new file.</summary>
public sealed record ConversionPass(string InputOptions, string OutputOptions, bool WritesOutput = true);

/// <summary>
/// The FFmpeg command of a conversion (Tartube's <c>FFmpegOptionsManager.get_system_cmd</c>): what Convert format…
/// shows and what <see cref="ConversionService"/> runs.
/// </summary>
public static partial class ConversionCommand
{
    /// <summary>What the first of two passes writes to: nothing is kept but its statistics.</summary>
    public const string NoOutput = "-";

    /// <summary>The audio files that Merge joins with a video of the same name, in the order they are looked for.</summary>
    private static readonly string[] AudioExtensions =
        [".mp3", ".m4a", ".aac", ".opus", ".ogg", ".flac", ".wav", ".vorbis", ".mka", ".alac", ".aiff", ".weba"];

    /// <summary>The audio file with the video's name beside it, or null.</summary>
    public static string? FindAudioFor(string video) =>
        AudioExtensions.Select(extension => Path.ChangeExtension(video, extension))
            .FirstOrDefault(audio => !string.Equals(audio, video, StringComparison.OrdinalIgnoreCase) && File.Exists(audio));

    /// <summary>The runs of FFmpeg for <paramref name="preset"/>; <paramref name="extension"/> is the new file's.</summary>
    public static IReadOnlyList<ConversionPass> Build(ConversionPreset preset, string extension)
    {
        var options = preset.Options ?? new FFmpegOptionSet();
        var extra = preset.AdditionalArgs?.Trim() ?? string.Empty;
        var before = "-hide_banner";
        if (options.OnlyAdditionalArgs)
            return [new ConversionPass(before, extra)];

        if (!string.IsNullOrWhiteSpace(options.HardwareDecoding))
            before += $" -hwaccel {options.HardwareDecoding}";

        var scale = ScaleFilter(preset.Resolution);
        switch (options.Output)
        {
            case FFmpegOutput.Merge:
                return [new ConversionPass(before, Join("-map 0:v -map 1:a -c copy", extra))];

            case FFmpegOutput.Thumbnail:
                // A frame that stands for the video, and not its first, which is often black
                return [new ConversionPass(before, Join(
                    options.Source == FFmpegSource.Video ? "-vf thumbnail" : null, "-frames:v 1 -update 1", extra))];

            case FFmpegOutput.Gif when options.BetterPalette:
                return [new ConversionPass(before, Join(
                    $"-filter_complex \"[0:v]{(scale == null ? "" : scale + ",")}split[a][b];[a]palettegen[p];[b][p]paletteuse\"", extra))];

            case FFmpegOutput.Gif:
                return [new ConversionPass(before, Join(scale == null ? null : $"-vf {scale}", extra))];

            default:
                return Media(preset, options, extra, extension, before, scale);
        }
    }

    /// <summary>The whole command as text, one line per run, to show it.</summary>
    public static string Describe(ConversionPreset preset, string input, string output)
    {
        var second = preset.Options is { Output: FFmpegOutput.Merge, OnlyAdditionalArgs: false }
            ? $" -i \"{Path.GetFileNameWithoutExtension(input)}.mp3\""
            : string.Empty;
        return string.Join(Environment.NewLine, Build(preset, Path.GetExtension(output).TrimStart('.')).Select(pass =>
            Join("ffmpeg", pass.InputOptions, $"-i \"{input}\"{second}", pass.OutputOptions, pass.WritesOutput ? $"\"{output}\"" : NoOutput)));
    }

    private static IReadOnlyList<ConversionPass> Media(ConversionPreset preset, FFmpegOptionSet options, string extra,
        string extension, string before, string? scale)
    {
        var encoder = preset.VideoCodec ?? string.Empty;
        var hasVideo = encoder.Length > 0;
        var (nvidia, amd) = (encoder.EndsWith("_nvenc", StringComparison.Ordinal), encoder.EndsWith("_amf", StringComparison.Ordinal));
        var twoPass = hasVideo && options.TwoPass && !string.IsNullOrEmpty(preset.VideoBitrate);

        var video = new List<string>();
        if (hasVideo)
            video.Add($"-c:v {encoder}");
        else
            video.Add("-vn");

        var audio = options.NoAudio
            ? "-an"
            : Join(string.IsNullOrEmpty(preset.AudioCodec) ? null : $"-c:a {preset.AudioCodec}",
                string.IsNullOrEmpty(preset.AudioBitrate) ? null : $"-b:a {preset.AudioBitrate}");

        if (!string.IsNullOrEmpty(preset.VideoBitrate))
            video.Add($"-b:v {preset.VideoBitrate}");
        if (scale != null)
            video.Add($"-vf {scale}");
        if (preset.CRF is { } quality && !twoPass)
        {
            // The card's encoders have their own names for it
            video.Add(nvidia ? $"-rc vbr -cq {quality}{(string.IsNullOrEmpty(preset.VideoBitrate) ? " -b:v 0" : "")}"
                : amd ? $"-rc cqp -qp_i {quality} -qp_p {quality}"
                : $"-crf {quality}");
        }

        if (FFmpegOptionSet.VideoEncoders.Contains(encoder))
            video.AddRange(Optimise(options, encoder, preset.CRF, twoPass, extension));

        if (nvidia)
            extra = EncoderSpeed().Replace(extra, match => "-preset " + NvidiaSpeed(match.Groups[1].Value));
        else if (amd)
            extra = EncoderSpeed().Replace(extra, match => "-quality " + AmdSpeed(match.Groups[1].Value));

        var picture = Join([.. video]);
        if (!twoPass || amd)
            return [new ConversionPass(before, Join(picture, audio, extra))];
        if (nvidia)
            return [new ConversionPass(before, Join(picture, "-multipass fullres", audio, extra))];

        return
        [
            new ConversionPass(before, Join(picture, "-an", WithPass(encoder, extra, 1), "-f null"), WritesOutput: false),
            new ConversionPass(before, Join(picture, audio, WithPass(encoder, extra, 2)))
        ];
    }

    private static IEnumerable<string> Optimise(FFmpegOptionSet options, string encoder, int? quality, bool twoPass, string extension)
    {
        bool Chosen(FFmpegOptimisations what) => (options.Optimisations & what) != 0;
        var (x264, x265) = (encoder == "libx264", encoder == "libx265");

        if (Chosen(FFmpegOptimisations.FastSeek))
            yield return "-g 15";

        // x265 has no film or still image tuning, and takes one; the card's encoders have none of them
        var tuning = new[]
            {
                (FFmpegOptimisations.Film, "film", x264),
                (FFmpegOptimisations.Animation, "animation", x264 || x265),
                (FFmpegOptimisations.Grain, "grain", x264 || x265),
                (FFmpegOptimisations.StillImage, "stillimage", x264),
                (FFmpegOptimisations.FastDecode, "fastdecode", x264 || x265),
                (FFmpegOptimisations.ZeroLatency, "zerolatency", x264 || x265)
            }
            .Where(t => t.Item3 && Chosen(t.Item1)).Select(t => t.Item2).Take(x265 ? 1 : 6).ToList();
        if (tuning.Count > 0)
            yield return "-tune " + string.Join(',', tuning);

        // H.264 only: H.265 is for newer devices
        if (Chosen(FFmpegOptimisations.OldDevices) && (twoPass || quality != 0) && (x264 || encoder.StartsWith("h264_", StringComparison.Ordinal)))
            yield return $"-profile:v {(encoder == "h264_amf" ? "constrained_baseline" : "baseline")} -level 3.0 -pix_fmt yuv420p";

        if (Chosen(FFmpegOptimisations.FastStart) && extension.ToLowerInvariant() is "mp4" or "mov" or "m4v" or "m4a")
            yield return "-movflags +faststart";

        if (options.LimitMbps is > 0 and var limit)
        {
            var buffer = limit * (options.LimitBufferSeconds is > 0 and var seconds ? seconds : FFmpegOptionSet.DefaultBufferSeconds);
            yield return $"-maxrate {Kilobits(limit)}k -bufsize {Kilobits(buffer)}k";
        }
    }

    private static string Kilobits(decimal megabits) => Math.Max(1, Math.Round(megabits * 1000)).ToString("0", CultureInfo.InvariantCulture);

    /// <summary>x265 is told about the passes in its own parameters; the others by FFmpeg.</summary>
    private static string WithPass(string encoder, string extra, int pass)
    {
        if (encoder != "libx265")
            return Join($"-pass {pass}", extra);
        return X265Parameters().IsMatch(extra)
            ? X265Parameters().Replace(extra, match => $"{match.Value}:pass={pass}")
            : Join($"-x265-params pass={pass}", extra);
    }

    private static string NvidiaSpeed(string speed) => speed switch
    {
        "ultrafast" or "superfast" => "p1",
        "veryfast" => "p2",
        "faster" or "fast" => "p3",
        "medium" => "p4",
        "slow" => "p5",
        "slower" => "p6",
        _ => "p7"
    };

    private static string AmdSpeed(string speed) => speed switch
    {
        "ultrafast" or "superfast" or "veryfast" or "faster" or "fast" => "speed",
        "medium" => "balanced",
        _ => "quality"
    };

    private static string? ScaleFilter(string? resolution)
    {
        var parts = (resolution ?? string.Empty).Split('x');
        return parts.Length == 2 && int.TryParse(parts[0], out var width) && int.TryParse(parts[1], out var height)
            ? $"scale={width}:{height}"
            : null;
    }

    private static string Join(params string?[] parts) => string.Join(' ', parts.Where(p => !string.IsNullOrWhiteSpace(p)));

    [GeneratedRegex(@"(?<!\S)-preset\s+(ultrafast|superfast|veryfast|faster|fast|medium|slower|slow|veryslow)(?!\S)")]
    private static partial Regex EncoderSpeed();

    [GeneratedRegex(@"(?<!\S)-x265-params\s+\S+")]
    private static partial Regex X265Parameters();
}
