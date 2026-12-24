using System;
using System.Linq;
using MakeItOffline.Avalonia.Models.Data;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>A profile's audio bit rate as the value of yt-dlp's --audio-quality.</summary>
internal static class AudioQuality
{
    /// <summary>The bit rates (kbps, 44.1 kHz stereo) of the Vorbis encoder's qualities 0 to 10.</summary>
    private static readonly int[] VorbisRates = [64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 500];

    /// <summary>The Opus encoder refuses more kbps than this for each channel.</summary>
    private const int OpusRatePerChannel = 256;

    /// <summary>
    /// The Vorbis encoder refuses a bit rate that is too high for mono or a low sample rate, so it is given the quality
    /// that reaches the rate for stereo. Opus is limited to what one channel may have, see
    /// <see cref="AllowMoreForOpus"/>. Others take the bit rate.
    /// </summary>
    public static string For(string? format, int kbps, bool youtubeDl)
    {
        if (IsOpus(format))
            kbps = Math.Min(kbps, OpusRatePerChannel);
        if (format?.Trim().Equals("vorbis", StringComparison.OrdinalIgnoreCase) != true)
            return $"{kbps}K";
        var quality = Array.FindIndex(VorbisRates, rate => rate >= kbps);
        if (quality < 0)
            quality = VorbisRates.Length - 1;
        // yt-dlp turns its scale (0 is best) into the encoder's; youtube-dl passes on a single digit as it is
        return (youtubeDl ? Math.Min(quality, 9) : 10 - quality).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Raises the Opus bit rate of <see cref="For"/> to the profile's (at most 512 kbps) once the video's details say that
    /// each sound it could be made from has two channels or more. Returns the new value, null when nothing changed.
    /// </summary>
    public static string? AllowMoreForOpus(OptionSet options, DownloadProfile profile, VideoData? video)
    {
        if (!IsOpus(profile.AudioFormat) || !int.TryParse(profile.AudioQuality?.Trim().TrimEnd('k', 'K'), out var kbps) || kbps <= OpusRatePerChannel)
            return null;
        var sounds = (video?.Formats ?? []).Where(f => !string.Equals(f.AudioCodec, "none", StringComparison.OrdinalIgnoreCase)).ToList();
        if (sounds.Count == 0 || sounds.Any(f => f.AudioChannels is not >= 2))
            return null;

        // The first is the profile's setting; its extra arguments come later and win
        if ((options.CustomOptions ?? []).FirstOrDefault(o => o.OptionStrings.Contains("--audio-quality", StringComparer.Ordinal)) is not Option<string> quality)
            return null;
        return quality.Value = $"{Math.Min(kbps, 2 * OpusRatePerChannel)}K";
    }

    private static bool IsOpus(string? format) => format?.Trim().Equals("opus", StringComparison.OrdinalIgnoreCase) == true;
}
