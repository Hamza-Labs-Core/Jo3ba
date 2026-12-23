using System;

namespace MakeItOffline.Avalonia.Services;

/// <summary>A profile's audio bit rate as the value of yt-dlp's --audio-quality.</summary>
internal static class AudioQuality
{
    /// <summary>The bit rates (kbps, 44.1 kHz stereo) of the Vorbis encoder's qualities 0 to 10.</summary>
    private static readonly int[] VorbisRates = [64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 500];

    /// <summary>
    /// The Vorbis encoder refuses a bit rate that is too high for mono or a low sample rate, so it is given the quality
    /// that reaches the rate for stereo. Others take the bit rate.
    /// </summary>
    public static string For(string? format, int kbps, bool youtubeDl)
    {
        if (format?.Trim().Equals("vorbis", StringComparison.OrdinalIgnoreCase) != true)
            return $"{kbps}K";
        var quality = Array.FindIndex(VorbisRates, rate => rate >= kbps);
        if (quality < 0)
            quality = VorbisRates.Length - 1;
        // yt-dlp turns its scale (0 is best) into the encoder's; youtube-dl passes on a single digit as it is
        return (youtubeDl ? Math.Min(quality, 9) : 10 - quality).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}
